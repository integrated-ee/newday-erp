# Home key figures — money, receivables, payables, the balance sheet, profit, VAT and work waiting, at a glance

**Goal.** A small business owner opens New Day and sees at once how much money there is in the bank and in cash, what
customers owe and how much of it is overdue, what the company owes and what falls due this week, the balance sheet
totals, this month's and this year's profit next to last year's, the VAT to pay for the period to file next, and what
waits for a person (Villem, 3 Dec 2026: "I want to see the key figures in one place: how much money there is, assets,
liabilities, unpaid sales invoices, unpaid purchase invoices and other useful things"). Every figure links to the list
or report behind it. Today the home page shows only the queue ("Nothing is waiting for you").

**Status.** Draft by the test author, 3 Dec 2026; open questions carry the test author's choices (the orchestrator
decides and logs them on #194). Builds on `docs/specs/balance-projection.md` (#303: balances read whole months from
`account_period_balance`), `docs/specs/paged-read-models.md` (#251: open items per party; list reads O(page)),
`docs/specs/bank-web.md` (`bank-account.list`: statement against ledger balance, uncleared entries),
`docs/specs/vat-returns-web.md` (#373: tax periods, due dates, statuses), `docs/specs/generated-module-routes.md`
(#376: declared module routes, generated OpenAPI, MCP read tools, generated web types),
`docs/specs/reports-and-navigation-ui.md` (#365: report pages and their addresses) and `docs/specs/slice-4/reporting.md`
(the standard `TB`, `BS`, `IS` definitions and the aged reports).

**Issues.** #403.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command, read or action · **Then** values,
what the person sees, or a typed error (`code`, field, rule). Ids start at **HK1**. Labels are given en / et; every new
label exists in both. Amounts in EUR, debit positive in the ledger, shown "owed positive" where said.

## Why "cash" must come from data

A company migrated from another accounting system keeps its own chart. An example:
bank and cash are **10111 Kassa**, **10121 LHV EUR**, **10122 LHV USD** and **10124 Maakleri raha**; the company bank
account LHV-EUR is linked to G/L 10121; the receivables and payables control accounts come from its posting groups.
So nothing here may assume a pack's account numbers (design rule 8). "Cash" is, from data only:

- the G/L accounts of the company's **bank accounts** (`bank-account.create` / `bank-account.update`, `GlAccount`), and
- the G/L accounts the company **marks as cash** — a new, country-neutral flag on the G/L account (section 1).

## Model (public surface)

### The cash marker on G/L accounts (finance)

- `account.create` gains `cash` (`bool`, default false) as its last member; `account.update` gains `cash`
  (`Optional<bool?>?`, as slice-1-hardening H8: left out keeps it, `true` marks, `false` or JSON `null` unmarks) as its
  last member, so the update-command rule (every nullable member optional or keep-on-null) holds without a new exception. Labels *Cash account* / *Rahakonto*; hint en *Counts as money in bank and cash on
  the home page (a till, a card or broker cash account). Bank accounts' G/L accounts count without it.* / et *Arvestatakse
  avalehel raha hulka (kassa, kaardi- või maaklerikonto). Pangakontode pearaamatukontod arvestatakse ka ilma selleta.*
- `AccountCreated`, `AccountUpdated` and `AccountState` gain `Cash` (an init-only member, false when absent, so every
  stored event and state reads as "not cash"). `account.update` changing only `cash` is a new version, like any change.
- Only an **asset** account can be a cash account: `cash` true on an account whose category is not `Asset` is refused
  `account.cash-not-asset` (field `cash`, rule `cash-account-is-asset`); changing a cash account's category away from
  `Asset` is refused with the same code on `category`. The chart's record view (`AccountView`) shows *Cash account*.
- Country packs may mark their own bank and cash accounts in a later pack version (open question 6); nothing in the
  core or in this change marks an account by its number.

### The key figures read (module `home`, in the reporting assembly)

A new hosted module **`home`** (`HomeModule`, in `NewDay.Modules.Reporting`, added to the shipped distribution after
`reporting`) declares one module route (generated-module-routes), mapped with `MapContract`, the only source of every
figure. It is its own module so the reporting module keeps exactly its six declared routes (GR23 is approved), and so
the home page's composition of finance, payments, bank and tax returns has one owner:

| Operation id | Method and path | Query record | 200 answer | Operation | Agent tool |
| --- | --- | --- | --- | --- | --- |
| `get_key_figures` | `GET /home/key-figures` | `KeyFiguresQuery(DateOnly? AsOf)` | `KeyFigures` | `home.read` | yes |

Tag `home`. Refusals: 400 (`contract.invalid-payload`, `auth.company-required`, `report.period-invalid` on
`asOf`), 401 (`auth.unauthenticated`), 403 (`auth.no-membership`, `auth.not-permitted`), 503
(`contract.read-unavailable`). `asOf` has the hint *The day the figures are as of, as yyyy-MM-dd; the company's today
when left out.*

**`home.read` is a member read** (open question 1): the identity policy permits it to every caller who may read the
company at all (a membership with any role; an agent acting for such a person), whatever the token's scopes and the
role's command patterns, exactly as it lets any member read `/queries/...` and `/queue`. `GET /me/commands` lists it
for every member. So a person with a narrow role still gets a home page.

In process, `KeyFiguresService` (namespace `NewDay.Modules.Reporting`) answers it:

```csharp
public sealed class KeyFiguresService
{
    public const string Operation = "home.read";
    public KeyFiguresService(ModuleCatalog catalog, ReadScope scope, Func<string, bool>? permits = null);
    public Task<KeyFigures> ReadAsync(KeyFiguresRequest request, CancellationToken cancellationToken = default);
}
public sealed record KeyFiguresRequest(DateOnly? AsOf = null);
```

`permits(operation)` answers whether the caller is permitted a route operation (the route passes
`ICommandAccessPolicy.PermitsOperation` for its caller); null permits everything (an in-process read). The service reads
only (committed state, read models, the kernel's balance reads through `ReadScope`), never writes, and is deterministic:
the same request on the same committed data gives the same answer. A bad request is a `ReportException` with typed
errors. All its ledger reads are one batch (one snapshot on PostgreSQL), as a report run is.

### The answer

```csharp
public sealed record KeyFigures(
    DateOnly AsOf, string Currency,
    CashFigures? Cash, OpenItemFigures? Receivables, OpenItemFigures? Payables,
    BalanceSheetFigures? BalanceSheet, ProfitAndLossFigures? ProfitAndLoss, VatFigures? Vat,
    IReadOnlyList<WorkFigure> Work);

public sealed record CashFigures(decimal Total, int UnclearedEntries, IReadOnlyList<BankAccountFigure> BankAccounts,
    IReadOnlyList<CashAccountFigure> Accounts, KeyFigureLink Link);
public sealed record BankAccountFigure(string Code, string Name, string Currency, string GlAccount, decimal Balance,
    DateOnly? StatementDate, decimal? StatementBalance, decimal? Difference, int UnclearedEntries, KeyFigureLink Link);
public sealed record CashAccountFigure(string Account, string Name, decimal Balance, KeyFigureLink Link);

public sealed record OpenItemFigures(decimal Open, decimal Overdue, int OverdueCount, DateOnly? OldestOverdueDueDate,
    int? OldestOverdueDays, decimal DueSoon, int DueSoonCount, DateOnly DueSoonTo, decimal Ledger, decimal Difference,
    KeyFigureLink Link);

public sealed record BalanceSheetFigures(decimal Assets, decimal Liabilities, decimal Equity, decimal Result,
    decimal LiabilitiesAndEquity, KeyFigureLink Link);

public sealed record ProfitAndLossFigures(PeriodFigures Month, PeriodFigures? MonthLastYear,
    PeriodFigures? YearToDate, PeriodFigures? YearToDateLastYear);
public sealed record PeriodFigures(DateOnly From, DateOnly To, decimal Revenue, decimal Expenses, decimal Profit,
    KeyFigureLink Link);

public sealed record VatFigures(string ReturnCode, IReadOnlyDictionary<string, string> ReturnLabels, DateOnly PeriodStart,
    DateOnly PeriodEnd, DateOnly To, DateOnly? DueDate, bool Overdue, bool Ended, decimal Payable, KeyFigureLink Link);

public sealed record WorkFigure(string Code, IReadOnlyDictionary<string, string> Labels, int Count, bool More,
    KeyFigureLink Link);

public enum KeyFigureLinkKind { List, Record, Report, AgedReport, GlDetail, VatPeriod, Queue, Page } // Page: auto-pack-updates §7 (#505)
public sealed record KeyFigureLink(KeyFigureLinkKind Kind, string Target, IReadOnlyList<KeyFigureLinkParameter> Parameters);
public sealed record KeyFigureLinkParameter(string Name, string Value);
```

On the wire (`ContractJson`): camelCase, enums kebab-case (`aged-report`, `vat-period`), dates `yyyy-MM-dd`, amounts JSON
numbers at currency precision. A section the caller may not read, or that the company cannot have (no tax return
offered), is `null`; it is never an error.

### What each figure is

`asOf` is the request's date or, when left out, `ReadScope.Today` (the company's today). Every amount is in the
company's base currency (`Currency`): ledger amounts are the journal lines' base amounts (foreign items at the rate
they were posted with, as every report reads them); open items are their base remaining (`RemainingAccounting`, as the
aged report). Nothing is revalued.

- **Cash.** The cash accounts are the distinct G/L accounts of every company bank account (blocked ones too) and every
  account marked cash. `Total` = the sum of their primary-ledger balances as of `asOf`, **each G/L account once** (two
  bank accounts on one G/L count it once). `BankAccounts`: every company bank account by code (ordinal); `Balance` is
  its G/L account's balance as of `asOf` (base currency); `StatementDate` / `StatementBalance` are those of its latest
  statement that is not void with `toDate` on or before `asOf` (by `toDate`, then import order), in the account's
  currency; `Difference` = statement balance − the G/L balance on the statement date, only for an account in the base
  currency (as `bank-account.list`, bank-web §4); `UnclearedEntries` = its entries that are unmatched or proposed now.
  `Accounts`: the marked cash accounts no bank account uses, by number (ordinal), each with its name and balance.
  `UnclearedEntries` of the section = the sum over bank accounts. An account neither marked nor a bank account's G/L
  never counts, whatever its number or name.
- **Receivables and payables** (`OpenItemFigures`, owed positive: a payable of 600.00 is 600.00). The items are the
  open items (remaining ≠ 0, not reversed) of customers (receivables) or of every other party kind (payables), as the
  aged report divides them, **as they are open now**, posted on or before `asOf` (open question 3). `Open` = the sum
  of their base remaining; `Overdue` = the sum over items due before `asOf` (exactly the aged report's overdue buckets,
  so an unapplied payment due before `asOf` lowers it); `OverdueCount` = the overdue items still owed (amount above
  zero); `OldestOverdueDueDate` = the earliest due date among those, `OldestOverdueDays` = days from it to `asOf`
  (both null when none); `DueSoonTo` = `asOf` + 6 days; `DueSoon` / `DueSoonCount` = the items owed with a due date from
  `asOf` to `DueSoonTo` (seven days, today included). `Ledger` = the balance as of `asOf` of the control accounts the
  company's customer (vendor) posting groups name, each account once, owed positive; `Difference` = `Ledger` − `Open`.
- **Balance sheet.** As the standard `BS` definition as of `asOf`, column `BALANCE`: `Assets` = `ASSETS`,
  `Liabilities` = `LIABILITIES`, `Equity` = `EQUITY`, `Result` = `RESULT` (income and expense accounts to date, flipped:
  the result not yet closed to equity), `LiabilitiesAndEquity` = `LIAB_EQUITY`. Computed from the balances by account
  category, so it needs no fiscal year. *Amended by `docs/specs/year-end-close.md` (#71):* the balances include
  closing entries, as the standard `BS`, so `Result` is the result of the years not yet closed and `Equity` holds the
  closed ones.
- **Profit and loss** (`PeriodFigures`, as the standard `IS` with `from`, `to`, column `PERIOD`; closing entries
  excluded, as the standard `IS` since `docs/specs/year-end-close.md`, #71): `Revenue` = `INCOME`
  (flipped), `Expenses` = `EXPENSES`, `Profit` = `RESULT` = revenue − expenses. `Month`: from the first day of
  `asOf`'s month to `asOf`. `YearToDate`: from the first day of the fiscal year that contains `asOf` to `asOf`; null when
  no fiscal year contains `asOf`. `MonthLastYear` and `YearToDateLastYear`: the same with `To` = `asOf` one year back
  (29 Feb → 28 Feb) and `From` = the first day of that month / of the fiscal year that contains that day; each null
  when no fiscal year contains the day one year back (the books do not reach it).
- **VAT** (country-neutral: the tax returns module and the tax categories, no country code). The return is one the
  company is offered (`tax-returns.definitions`) that has a settlement setup (`TaxReturnSlots.Settlement`: it declares
  a payable); when several, the first by return code (ordinal). The period is **the one to file next**: the oldest
  period of that return that has ended (as of `asOf`) and has no counting filing; when there is none, the period that
  contains `asOf`. `To` = the earlier of `PeriodEnd` and `asOf`. `Payable` = minus the net movement from `PeriodStart`
  to `To` on the company's tax accounts (the payable, deductible and reverse-charge payable accounts of its tax
  categories, each once): positive to pay, negative to reclaim. `DueDate` as the tax period list gives it
  (vat-returns-web §1); `Ended` = `asOf` is after `PeriodEnd`; `Overdue` = no counting filing and `asOf` is after the
  due date (the list's rules, read at `asOf` instead of today). Null when the tax returns module is not installed or no return with a settlement is
  offered. Open question 4 says why this is the booked VAT, not the return's boxes.
- **Work waiting** (`Work`, always present, in this order; an item is listed only when its module is installed):

  | `Code` | What is counted | Labels en / et | Link |
  | --- | --- | --- | --- |
  | `approvals` | open queue items of the company (`approval.queue`) | *Waiting for approval* / *Ootab kinnitamist* | `queue` |
  | `bank-entries` | `bank-entry.list?status=unmatched` | *Bank entries to match* / *Sobitamata pangakanded* | list `bank-entry.list`, `status=unmatched` |
  | `bank-proposals` | `bank-proposal.list` | *Bank proposals to confirm* / *Kinnitamata pangaettepanekud* | list `bank-proposal.list` |
  | `inbox` | `inbox.items?status=new` | *New in the inbox* / *Uued sisendkaustas* | list `inbox.items`, `status=new` |
  | `e-invoices` | `e-invoice.inbound-list?status=received` | *Received e-invoices* / *Saabunud elektroonilised arved* (the label names no country format: core is country-neutral, decision on #194) | list `e-invoice.inbound-list`, `status=received` |
  | `follow-ups` | `follow-up.list?ownerId=$me`: the reader's own open follow-ups; `$me` is the query's own filter value, resolved to the reader; 0 while the sales assistant is off ([sales-assistant](sales-assistant.md) decision 18, #582) | *Follow-ups* / *Järelkontaktid* | list `follow-up.list`, `ownerId=$me` |
  | `pack-updates` | the company's country packs whose automatic update is unread, or whose status is *Needs confirmation* or *Automatic update refused*; listed only when finance is installed and the caller is permitted `countrypack.apply` (auto-pack-updates §7, #505) | *Country pack updates* / *Riigipaketi uuendused* | page `system-modules` |

  The `bank-entries` and `bank-proposals` counts come from the company's `bank.account-uncleared` row (the open
  entries per bank account and how many of them have a standing proposal; ADR 0030): the same counts as the two lists
  (`bank-entries` = open − proposed, `bank-proposals` = proposed), read without paging through entries, which HK61's
  bound needs. The `inbox`, `e-invoices` and `follow-ups` counts read at most 101 rows of their list (one page). Every count is shown
  the same way: `Count` is exact up to 100; with more, `Count` is 100 and `More` is true (the web shows *100+*).

### Links

Every card's figures share the card's `Link`; per-account and per-period figures carry their own. A link is data, so
the web renders it through one generic function of its kind, never a per-figure map:

| `Kind` | `Target` | `Parameters` (in this order) | Web address |
| --- | --- | --- | --- |
| `list` | a list view id (`bank-account.list`) | its filters (`status=unmatched`) | `/views/{target}?{parameters}` |
| `record` | an entity (`company-bank-account`, `account`) | `id` | `/records/{target}/{id}` |
| `report` | a statement code (`BS`, `IS`) | `from` (when given), `to` | `/reports/run/{target}?{parameters}` |
| `aged-report` | `receivables` or `payables` | `asOf` | `/reports/aged/{target}?asOf=…` |
| `gl-detail` | `gl-detail` | `from`, `to`, `accounts` | `/reports/gl-detail?{parameters}` |
| `vat-period` | a return code | `periodStart` | `/vat-returns/{target}/{periodStart}` |
| `queue` | `home` | — | `#queue` (the queue below the panel) |

The links: cash → list `bank-account.list`; a bank account → record `company-bank-account` `id` = code; a cash account
→ record `account` `id` = number; receivables / payables → aged report at `asOf`; balance sheet → report `BS`
`to=asOf`; each P&L period → report `IS` `from`, `to`; VAT → its period; work items as the table above. Every value is
URI-encoded by the web; parameter order is the table's.

### Permissions

Every financial section needs `reporting.read`; only the work card is a member read (open question 2, decided):

| Section | Needs | Why |
| --- | --- | --- |
| `cash` | `reporting.read` | bank and cash balances are financial data (decision on open question 2, 3 Dec 2026), although `bank-account.list` and the chart's balances are member reads today |
| `receivables`, `payables` | `reporting.read` | the aged reports |
| `balanceSheet`, `profitAndLoss` | `reporting.read` | the `BS` and `IS` reports |
| `vat` | `reporting.read` | the VAT returns routes |
| `work` | membership only | the queue and the lists behind it |

A section whose operation the caller is not permitted is null and **is not computed**: its reads do not run. So a member
without `reporting.read` gets an answer with only `work` (and `asOf`, `currency`), and the kernel's balance reads do not
run at all for it.

### Read cost

The read is bounded by the company's accounts, bank accounts, tax periods and distinct due dates of open items — never
by its journal lines, bank entries or open items:

- Balances come from the balance projection (BP: at most one row per month and key over the range, and journal lines
  only of the partial months at the ends of a range: here `asOf`'s month and the same month a year back).
- Open items come from a read model of **open amounts per company, side (receivable or payable) and due date** (count
  and sum of the owed items, sum of the credits), kept in the commit like the open-item list index (paged-read-models
  L30–L40), plus the open items posted after `asOf` (normally none for today). Its exact form is the implementer's;
  the bound below is the contract.
- Bank figures read per bank account a bounded number of states (its latest statement and an uncleared count kept with
  it), never its entries; the work card's bank counts read the same uncleared row, the `inbox` and `e-invoices`
  counts one page each.

## 1. The cash marker (finance)

| # | Given | When | Then |
| --- | --- | --- | --- |
| HK1 | A company | `account.create` 10111 "Kassa", Asset, `cash` true | `account.created` (10111, Kassa, Asset, direct posting, `Cash` true); state version 1 with `Cash` true. Simulate gives the same events and writes nothing |
| HK2 | 10124 "Maakleri raha" (Asset, not cash) | `account.update` 10124 `cash` true; then only a new name (`cash` left out); then `cash` false (or JSON null) | Version 2 with `Cash` true; version 3 keeps `Cash` true (left out keeps); unmarking is a new version with `Cash` false; marking an account already cash changes nothing |
| HK3 | — | `account.create` 40100 Income with `cash` true; 10111 cash, then `account.update` 10111 `category` Expense | `account.cash-not-asset` on `cash` (rule `cash-account-is-asset`); `account.cash-not-asset` on `category`. Nothing written, in simulate and execute alike |
| HK4 | An `account.created` stored before this change (no `cash` in its JSON) | Read the account | `Cash` false |
| HK5 | The shipped contracts | Generate | `account.create` and `account.update` have `cash` (boolean; on update nullable and never required), labelled *Cash account* / *Rahakonto*, with the hint above; `AccountView` has `cash` |

## 2. The key figures (in memory)

**The givens (HK-data).** Company "Esimene OÜ", EUR, the Estonian pack applied (test data only: the
read is country-neutral), fiscal years 2025 and 2026, today **3 Dec 2026**. Its own accounts: 10111 Kassa (cash),
10121 LHV EUR, 10122 LHV USD, 10124 Maakleri raha (cash), 10500 Antud laenud (an asset, not cash), 30100 Osakapital
(Equity), 40100 Muud tulud (Income), 50100 Muud kulud (Expense). USD at 0.92 from 1 Nov 2026. Bank accounts LHV-EUR
(G/L 10121, EUR) and LHV-USD (G/L 10122, USD). Customers C "Acme OÜ", D "Beta AS"; vendor V "Tarnija AS". Postings:

| # | Date | What | Lines (or document) |
| --- | --- | --- | --- |
| J1 | 2 Jan 2025 | opening (test journal) | 10121 +5000.00, 10111 +120.50, 10124 +2500.00, 10122 +920.00, 10500 +10000.00, 30100 −18540.50 |
| J2 | 10 Jun 2025 | income | 10500 +5000.00, 40100 −5000.00 |
| J3 | 2 Dec 2025 | income | 10500 +1000.00, 40100 −1000.00 |
| J4 | 4 Dec 2025 | expense | 50100 +300.00, 10500 −300.00 |
| J5 | 15 Mar 2026 | expense | 50100 +250.00, 10500 −250.00 |
| SI-1 | 1 Nov 2026, due 15 Nov | C, 350.00 + VAT 24 % | 434.00 |
| SI-4 | 20 Nov 2026, due 4 Dec | C, 100.00 USD + VAT = 124.00 USD at 0.92 | 114.08 (revenue 92.00, VAT 22.08) |
| SI-2 | 25 Nov 2026, due 9 Dec | D, 100.00 + VAT | 124.00 |
| SI-3 | 1 Dec 2026, due 15 Dec | C, 200.00 + VAT | 248.00 |
| PR-1 | 10 Nov 2026 | C pays 200.00 into 10121, applied to SI-1 | SI-1 remaining 234.00 |
| PR-2 | 2 Dec 2026 | D pays 50.00 into 10111, not applied | its own item −50.00, due 2 Dec |
| PI-1 | 1 Nov 2026, due 15 Nov | V, 1000.00 exempt (to the pack's purchases account) | 1000.00 |
| PM-1 | 12 Nov 2026 | 400.00 to V from 10121, applied to PI-1 | PI-1 remaining 600.00 |
| PI-2 | 20 Nov 2026, due 4 Dec | V, 300.00 exempt | 300.00 |
| PI-3 | 2 Dec 2026, due 31 Dec | V, 500.00 exempt | 500.00 |
| S-11 | 1–30 Nov 2026 | LHV-EUR statement: opening 5000.00, +200.00 (10 Nov), −400.00 (12 Nov, end-to-end id `PM-1`), −2.50 (30 Nov), closing 4797.50 | 3 entries, none cleared |
| S-USD | 1–30 Nov 2026 | LHV-USD statement: opening = closing 1000.00 USD, no lines | — |

| # | Given | When | Then |
| --- | --- | --- | --- |
| HK10 | HK-data | Key figures (no `asOf`) | `asOf` 2026-12-03, currency EUR, every section present (a reader permitted everything) |
| HK11 | HK-data | Cash | `Total` 8390.50 (10111 170.50 + 10121 4800.00 + 10122 920.00 + 10124 2500.00); 10500 never counts. `BankAccounts`: LHV-EUR (EUR, 10121, balance 4800.00, statement 30 Nov 4797.50, difference −2.50, uncleared 3), LHV-USD (USD, 10122, balance 920.00, statement 30 Nov 1000.00, difference null, uncleared 0). `Accounts`: 10111 Kassa 170.50, 10124 Maakleri raha 2500.00 (10121, 10122 are bank accounts' and not repeated). `UnclearedEntries` 3. Links: list `bank-account.list`; record `company-bank-account` `LHV-EUR`; record `account` `10111` |
| HK12 | HK-data | Receivables | `Open` 670.08 (234.00 + 114.08 + 124.00 + 248.00 − 50.00); `Overdue` 184.00 (SI-1 234.00, PR-2 −50.00); `OverdueCount` 1; oldest overdue 2026-11-15, 18 days; `DueSoonTo` 2026-12-09; `DueSoon` 238.08, count 2 (SI-4 due 4 Dec, SI-2 due 9 Dec; SI-3 due 15 Dec is not); `Ledger` 670.08; `Difference` 0. Link: aged report `receivables`, `asOf=2026-12-03` |
| HK13 | HK-data | Payables | `Open` 1400.00; `Overdue` 600.00, count 1, oldest 2026-11-15 (18 days); `DueSoon` 300.00, count 1; `Ledger` 1400.00 (2100's credit, owed positive); `Difference` 0. Link: aged report `payables` |
| HK14 | HK-data | Balance sheet | `Assets` 24510.58, `Liabilities` 1578.08 (2100 1400.00 + 2410 178.08), `Equity` 18540.50, `Result` 4392.00 (income 6742.00 − expenses 2350.00 to date), `LiabilitiesAndEquity` 24510.58. Link: report `BS`, `to=2026-12-03` |
| HK15 | HK-data | Profit and loss | `Month` 1–3 Dec 2026: revenue 200.00, expenses 500.00, profit −300.00. `MonthLastYear` 1–3 Dec 2025: 1000.00, 0.00, 1000.00 (J4 on 4 Dec 2025 is after the day and left out). `YearToDate` 1 Jan–3 Dec 2026: 742.00, 2050.00, −1308.00. `YearToDateLastYear` 1 Jan–3 Dec 2025: 6000.00, 0.00, 6000.00. Links: report `IS` with `from`, `to` of each |
| HK16 | HK-data | VAT | KMD (the pack's return with a settlement; VD has none), November: start 2026-11-01, end 2026-11-30, `To` 2026-11-30, due 2026-12-20, not overdue, ended; `Payable` 130.08 (84.00 + 22.08 + 24.00 on 2410). Link: VAT period `KMD`, `periodStart=2026-11-01` |
| HK17 | HK-data, then `vat.file-return` KMD November (manual) | VAT | December: start 2026-12-01, end 2026-12-31, `To` 2026-12-03, due 2027-01-20, not ended; `Payable` 48.00 (SI-3). The settlement of November (dated 30 Nov) moved November to the authority account; nothing of it shows in December |
| HK18 | HK-data | Work | In order: `approvals` 0 (link `queue`), `bank-entries` 2 (the +200.00 and −2.50 lines; link list `bank-entry.list` `status=unmatched`), `bank-proposals` 1 (the `PM-1` line; link list `bank-proposal.list`). No `inbox` or `e-invoices` item: their modules are not installed. Then `pack-updates` 0 (link page `system-modules`; auto-pack-updates, #505: finance is in HK-data's catalog and `permits` is null). Labels en and et as the table |
| HK19 | HK-data | Key figures `asOf` 2026-11-30 | Cash 10121 4800.00, 10111 120.50 (PR-2 is later), total 8340.50; LHV-EUR statement 30 Nov; receivables without SI-3 and PR-2 (posted later): `Open` 472.08, `Overdue` 234.00 (SI-1, 15 days), `DueSoon` (to 6 Dec) 114.08 count 1; `Month` 1–30 Nov 2026; `MonthLastYear` 1–30 Nov 2025 (nothing: zeros, present); VAT November, `To` 2026-11-30 |
| HK20 | HK-data | Key figures `asOf` 2026-11-29 | LHV-EUR has no statement on or before the day: `StatementDate`, `StatementBalance`, `Difference` null; uncleared still 3 (now) |

### Edge cases

| # | Given | When | Then |
| --- | --- | --- | --- |
| HK21 | A company with only its chart (the pack applied; no bank account, nothing posted, nothing marked) | Key figures | Cash `Total` 0, no bank accounts, no accounts; receivables and payables all 0, counts 0, oldest null; balance sheet 0; P&L month and YTD 0 (present); last year null (no fiscal year 2025); VAT: KMD, the period that contains `asOf`, `Payable` 0; work counts 0 |
| HK22 | HK-data; a second bank account LHV-2 on G/L 10121 too; 10121 also marked cash | Cash | `Total` still 8390.50 (10121 once); LHV-EUR and LHV-2 each show balance 4800.00; 10121 is not in `Accounts` |
| HK23 | HK-data; LHV-USD blocked | Cash | LHV-USD still listed and counted (money is money while blocked) |
| HK24 | HK-data; an invoice SI-5 to C dated 10 Dec 2026 (after `asOf`), and a test-journal posting of 10121 +77.00 / 40100 −77.00 dated 10 Dec | Key figures `asOf` 2026-12-03; then `asOf` 2026-12-10 | At 3 Dec nothing of either (open, ledger, cash, P&L); at 10 Dec both count and receivables' `Difference` is 0 |
| HK25 | HK-data | Key figures `asOf` 1899-12-31 | `ReportException` `report.period-invalid` (field `asOf`); over REST 400 |
| HK26 | 150 unmatched entries on LHV-EUR | Work | `bank-entries`: `Count` 100, `More` true; with 100 exactly: `Count` 100, `More` false |
| HK27 | HK-data; a second company B of the tenant with its own bank account and postings | Key figures of A | Nothing of B in any figure |
| HK28 | HK-data at `asOf` 29 Feb 2028 (leap day; fiscal years to 2028) | P&L | `MonthLastYear` and `YearToDateLastYear` end on 28 Feb 2027 |
| HK29 | HK-data; the fiscal year 2025 not opened | P&L | `MonthLastYear` and `YearToDateLastYear` null; `Month` and `YearToDate` as HK15 |
| HK30 | HK-data | Key figures twice; and replayed (in memory `Replay()`) | Identical answers (deterministic; replay = state) |

## 3. Permissions

| # | Given | When | Then |
| --- | --- | --- | --- |
| HK40 | HK-data; `permits` refuses `reporting.read` | Key figures | `Work` as HK18; `Cash`, `Receivables`, `Payables`, `BalanceSheet`, `ProfitAndLoss`, `Vat` null; `AsOf` and `Currency` as HK10; no exception. No balance read ran at all (no projection row, no journal entry read) |
| HK41 | HK-data; `permits` refuses everything | Key figures | Still an answer: as HK40 (work needs membership only, which the route checked), but without `pack-updates`, which needs `countrypack.apply` (auto-pack-updates, #505) |
| HK42 | The real host; the accountant with `reporting.read`; the same without it (a narrower token) | `GET /home/key-figures`; `GET /me/commands` | Both 200; the first has every section, the second `cash`, `receivables`, `payables`, `balanceSheet`, `profitAndLoss`, `vat` null and `work` present. Both lists contain `home.read` |
| HK43 | The real host; a person with no membership in the company | `GET /home/key-figures` | 403 `auth.no-membership` |
| HK44 | The real host; the accountant's MCP agent with `reporting.read` | `tools/list`; `tools/call get_key_figures` `{ asOf }` | `get_key_figures` listed, read-only; its structured content equals the REST answer to `?asOf=` the same day (deep equal) |

## 4. Parity with the reports (property-tested)

| # | Property |
| --- | --- |
| HK50 | Over random postings in November 2026 (the company's own accounts of each category, random cash marks, three bank accounts on G/L accounts of the setup, one of them also marked), random sales and purchase invoices in EUR and USD with random due dates, random payments applied or not, read on 15 Nov (the ledger figures (a)–(c): a later payment may still settle an item) and on 30 Nov and 31 Dec (on or after every posting and settlement: all figures): (a) cash `Total` = the sum of the closing balances in `TB` (from the fiscal year start to `asOf`) of exactly the bank accounts' and marked accounts' G/L accounts, each once; (b) `BalanceSheet` = `BS` to `asOf`, rows `ASSETS`, `LIABILITIES`, `EQUITY`, `RESULT`, `LIAB_EQUITY`, column `BALANCE`; (c) each P&L period = `IS` `from`, `to`, rows `INCOME`, `EXPENSES`, `RESULT`, column `PERIOD`; (d) receivables and payables `Open` = the aged report's `Total` at `asOf`, `Overdue` = the sum of its overdue bucket totals, `OverdueCount` = its items with days overdue > 0 and owed > 0, `Ledger` = the sum of its control accounts' `Ledger` (when the posting groups' accounts are those of the items); (e) each bank account's statement figures = its `bank-account.list` row's (when its latest statement is on or before `asOf`) |
| HK51 | On PostgreSQL, the same commands and `asOf` give the same answer as in memory (JSON equal) |

## 5. Read cost

| # | Given | When | Then |
| --- | --- | --- | --- |
| HK60 | Two companies alike but for volume: the same accounts, bank accounts, tax periods and due dates (20); the small one has 40 open invoices, 150 unmatched bank entries and 2 postings a month for 24 months (January 2025 to December 2026), the large one 400 invoices, 1500 entries and 20 postings a month; both post the same in December 2026 and December 2025 | Key figures `asOf` the 15th of the last month, in memory, through `CountingStateStore` and `CountingKernelHistory` | The large company's read takes at most the small one's states + 20 (not ten times as many); in both, every journal entry read is dated in `asOf`'s month or the same month a year back (at most 16 more, the journal position); projection rows at most (months of the ranges) × keys |
| HK61 | HK60 on PostgreSQL with `pg_stat_statements` (a container of its own) | The same read | Buffers over the large company at most 1.5 × those over the small one + 32 (BP19's measure); summing lines or reading every item grows about tenfold |

## 6. The generated contract

| # | Given | When | Then |
| --- | --- | --- | --- |
| HK70 | The shipped modules | Generate | `GET /home/key-figures`, operation id `get_key_figures`, tag `home` (declared by module `home`, not `reporting`), `x-operation` `home.read`; one query parameter `asOf` (optional, `date`, a description); 200 `$ref` `KeyFigures`; 400, 401, 403, 503 `ErrorResponse`. The checked-in `contracts/openapi.json` has it |
| HK71 | The shipped modules | Generate | `KeyFigures`, `CashFigures`, `BankAccountFigure`, `CashAccountFigure`, `OpenItemFigures`, `BalanceSheetFigures`, `ProfitAndLossFigures`, `PeriodFigures`, `VatFigures`, `WorkFigure`, `KeyFigureLink`, `KeyFigureLinkParameter` are made from their records (members camelCase; `KeyFigures` under `components/schemas`, the nested records inlined or referenced as the generator does); `KeyFigureLink.kind` enum `list, record, report, aged-report, gl-detail, vat-period, queue`; amounts numbers, dates `date` |
| HK72 | The shipped modules | `ToMcpTools()` | `get_key_figures` after `explain`, read-only, input properties exactly `asOf`, none required, provider-safe; the checked-in `mcp-tools.json` has it; nothing of it in the UI metadata |
| HK73 | `web/src/api/keyFigures.ts` | Read it; `generate-contracts.mjs --check` | It imports its types from `./generated/openapi` and declares none of `KeyFigures`, `CashFigures`, `BankAccountFigure`, `CashAccountFigure`, `OpenItemFigures`, `BalanceSheetFigures`, `ProfitAndLossFigures`, `PeriodFigures`, `VatFigures`, `WorkFigure`, `KeyFigureLink` as an interface or object type literal; the generated module has `/home/key-figures` and `KeyFigures`; the check exits 0 |

## 7. The home page (web)

`KeyFiguresClient.keyFigures(companyId, { asOf? }, signal?)` (`web/src/api/keyFigures.ts`, implemented by
`HttpApiClient` on `GET /home/key-figures` with the company header; `parseJsonExact`, so amounts stay exact text; a 4xx
rejects with `KeyFiguresRequestError` carrying the status and `errors`). `keyFigureHref(link)` builds a link's address
(the table above). The panel is `KeyFiguresPanel` (`web/src/home/KeyFiguresPanel.tsx`), shown by `HomePage` above the
queue: after the page heading and the palette hint, before the queue's table (or its *Nothing is waiting for you.*),
which gets `id="queue"`. Amounts are the server's text, padded to 2 decimals, never rounded, grouped as the reports
group them (`8,390.50`, et `8 390,50` with a no-break space), negatives with a minus. The page heading stays *Queue* / *Töölaud* in this change (open question 9). The fixtures are
the server's JSON for HK10–HK18 (`web/src/test/keyFiguresFixtures.ts`).

| # | Given | When | Then |
| --- | --- | --- | --- |
| HK80 | HK10's answer | Open `/` | One request `keyFigures("demo", {})` (no `asOf`: the server's today). A region *Key figures* / *Põhinäitajad* (named by its level-2 heading) before the queue's items. Cards in this order, each an `article` named by its heading: *Money* / *Raha*, *Receivables* / *Nõuded*, *Payables* / *Võlad*, *Balance sheet* / *Bilanss*, *Profit* / *Kasum*, *VAT* / *Käibemaks*, *Waiting for you* / *Sind ootab* |
| HK81 | HK80 | Read *Money* | Big figure `8,390.50 EUR`; secondary line *3 bank entries to match* / *3 sobitamata pangakannet*; a list of the bank accounts and cash accounts: *LHV-EUR* `4,800.00` with *Statement 4,797.50, difference -2.50* / *Väljavõte 4 797,50, vahe -2,50*, *LHV-USD* `920.00` with *Statement 1,000.00 USD*, *10111 Kassa* `170.50`, *10124 Maakleri raha* `2,500.00`. Links: the heading to `/views/bank-account.list`, each bank account to `/records/company-bank-account/LHV-EUR`, each cash account to `/records/account/10111` |
| HK82 | HK80 | Read *Receivables* and *Payables* | *Receivables* `670.08 EUR`, *184.00 overdue (1 invoice), oldest 18 days* / *184,00 üle tähtaja (1 arve), vanim 18 päeva*; *238.08 due in 7 days* / *238,08 tasumisele 7 päeva jooksul*; link `/reports/aged/receivables?asOf=2026-12-03`. *Payables* `1,400.00 EUR`, *600.00 overdue (1 invoice), oldest 18 days*, *300.00 due in 7 days*; link `/reports/aged/payables?asOf=2026-12-03`. A `difference` other than 0 adds *Differs from the ledger by {amount}* / *Erineb pearaamatust {amount} võrra* (`role="status"`); 0 shows nothing |
| HK83 | HK80 | Read *Balance sheet* and *Profit* | *Assets* / *Varad* `24,510.58`, *Liabilities* / *Kohustused* `1,578.08`, *Equity* / *Omakapital* `22,932.50` (equity + result, with *incl. result 4,392.00* / *sh tulem 4 392,00*); link `/reports/run/BS?to=2026-12-03`. *Profit*: *This month* / *See kuu* `-300.00` with *Revenue 200.00, expenses 500.00* / *Tulud 200,00, kulud 500,00* and *Last year 1,000.00* / *Eelmine aasta 1 000,00*; *Year to date* / *Aasta algusest* `-1,308.00` with *Last year 6,000.00*; each period's name is a link to `/reports/run/IS?from=…&to=…`. Each card's heading is its link |
| HK84 | HK80 | Read *VAT* | *KMD 2026-11-01 – 2026-11-30*, big figure `130.08 EUR` *to pay* / *tasuda*, *Due 2026-12-20* / *Tähtaeg 20.12.2026*, in Estonian with the period as *KMD 01.11.2026 – 30.11.2026*; link `/vat-returns/KMD/2026-11-01`. A negative payable shows its absolute amount with *to reclaim* / *tagasi saada*; `overdue` adds *Overdue* / *Tähtaeg möödas* (`role="status"`) |
| HK85 | HK80 | Read *Waiting for you* | Only items with a count above 0, in the server's order, each a link with the item's label in the UI language and the count: *Bank entries to match 2* → `/views/bank-entry.list?status=unmatched`; *Bank proposals to confirm 1* → `/views/bank-proposal.list`. `more` shows *100+*. All counts 0: *Nothing is waiting.* / *Midagi ei oota.* An `approvals` item links to `#queue` |
| HK86 | An answer with `cash`, `receivables`, `payables`, `balanceSheet`, `profitAndLoss`, `vat` null (HK40) | Open `/` | Only *Waiting for you*; no error, no empty card, no request for anything else |
| HK87 | HK21's answer (all zero, no bank account) | Read the cards | *Money* `0.00 EUR` and *No bank or cash accounts yet* / *Pangakontosid ega rahakontosid pole veel*; receivables *Nothing open* / *Midagi pole tasumata*; payables likewise; *Profit* periods `0.00`, no *Last year* line when last year is null; VAT `0.00 EUR` |
| HK88 | The request pending | Open `/` | The panel shows *Loading key figures…* / *Põhinäitajate laadimine…* (`role="status"`, `aria-busy="true"`); the queue loads on its own and shows independently |
| HK89 | The request fails (network, 5xx) | Open `/` | *Key figures could not be loaded.* / *Põhinäitajaid ei õnnestunud laadida.* (`role="alert"`) with *Try again* / *Proovi uuesti*, which asks again; the queue still shows. A 403 shows nothing (no panel) |
| HK90 | Estonian UI | Read the panel | Amounts `8 390,50 EUR`, `-300,00`; dates `dd.MM.yyyy`, as everywhere in the Estonian UI; every heading and line in Estonian; work labels from `labels.et` |
| HK91 | Phone width (390 px) | Open `/` | The cards stack in one column in the same order (CSS grid `auto-fit`, minimum 16rem; checked by the e2e at 390 × 844: every card's left edge is the same and no horizontal scroll) |
| HK92 | Company switched | Switch from Demo to Näidis | A new request with the new company; the old answer is not shown for the new company |

Decided details of the wording (orchestrator, 3 Dec 2026): one unmatched bank entry reads *1 bank entry to match* /
*1 sobitamata pangakanne* (more: *{count} bank entries to match* / *{count} sobitamata pangakannet*); the overdue line
reads *({count} invoices)* / *({count} arvet)* for more than one invoice (*(1 invoice)* / *(1 arve)* for one); when the
overdue count is 0 or there is no oldest overdue date the line is *{amount} overdue* / *{amount} üle tähtaja* alone; a
bank account's statement shows its currency only when it is not the base currency (*Statement 1,000.00 USD*, but
*Statement 4,797.50, difference -2.50*).

## 8. Mock and e2e

The mock server (`web/mock/keyFigures.ts`) answers `GET /home/key-figures` for company `demo` with the HK10 answer
(`asOf` from the query when given) and for `naidis` with HK21's; a user without `reporting.read` gets HK40's (every
financial section null, work only). `npm run dev:mock` and the screenshot run show the panel.

| # | Given | When | Then |
| --- | --- | --- | --- |
| HK95 | The mock, admin@dev | Sign in | The *Key figures* region with *Money* `8,390.50 EUR` and *Receivables* `670.08 EUR`, above the queue's first item; clicking *Receivables* opens `/reports/aged/receivables?asOf=2026-12-03` |
| HK96 | The mock, Estonian | Sign in | *Põhinäitajad*, *Raha* `8 390,50 EUR` |
| HK97 | The mock, 390 × 844 | Sign in | The cards are in one column; no horizontal scroll |
| HK98 | The mock, company Näidis | Switch company | *Money* `0.00 EUR` and *No bank or cash accounts yet* |

## Invariants touched (property-tested)

- Parity: every key figure equals the report it links to for the same date (HK50), on both kernels (HK51).
- Replay = state (HK30): the figures are a function of committed state and read models.
- The read never grows with lines, entries or items (HK60, HK61).
- The web computes no amount: every amount shown is the server's text, only formatted (HK81–HK85); equity shown is
  the one sum the panel adds (`equity` + `result`), from exact text (open question 7).

## Not in this change

- Marking the migrated company's 10111 and 10124 as cash (two `account.update` commands, a one-off for the migration
  tool), and the pack marking its own bank and cash accounts (open question 6).
- Charts, sparklines and trends; choosing a different `asOf` on the page; per-person choice of cards; cash forecasts.
- A key figure for inventory or WIP (no inventory module yet).
- Read permissions on lists (ui-permissions "Not in this change"): `bank-account.list` and the chart still show balances
  to every member; only the home page's cash card is behind `reporting.read` (open question 2).

## Open questions (with the test author's choices)

1. **Who may call the read.** Chosen: a new route operation `home.read` that the identity policy permits to every member
   (no scope, no role pattern), and per-section checks of `reporting.read` inside. Why: the read must not fail for a
   narrow role, the generated web types and the MCP tool need an operation (GR27/GR28 generate only endpoints with
   `x-operation`; `AgentReadable` needs one), and a scope every role must carry would need every custom permission set
   to be changed. *Alternative:* no operation (the handler checks membership itself) and a hand-written web type, no
   MCP tool. Needs the orchestrator's decision (a security choice in the identity policy: a "member operation").
2. **Section permissions. Decided (orchestrator, 3 Dec 2026):** every financial section, cash included, needs
   `reporting.read`; bank and cash balances are financial data. A member without it sees only the work card. The test
   author had proposed member-visible cash (following today's member reads of `bank-account.list` and the chart's
   balances); the decision tightens access and never loosens it. `home.read` stays a member operation (question 1), so
   the page always loads.
3. **Open items as they are now.** The receivables and payables sections take the items open now, posted on or before
   `asOf`, aged at `asOf`; a settlement dated after `asOf` is not undone (the aged report undoes it, at the cost of
   reading every item's history). For today, the default, both agree; for a past `asOf` the cards can differ from the
   aged report by settlements made since, and `Difference` shows it. *Alternative:* the aged report's own computation,
   O(items).
4. **VAT is the booked VAT** on the tax accounts for the period, not the return's payable boxes: the boxes need every
   tax line of the period (O(lines)); the tax accounts' movement is one projection read and equals the return's payable
   when the return reconciles (vat-returns-web §4 shows when it does not). Tax date and posting date may differ for a
   few documents; the period page is one click away. The return is the first offered one with a settlement setup;
   "the period to file next" is the oldest ended unfiled period, else the current one.
5. **"Due in the next 7 days"** is `asOf` to `asOf` + 6 (seven calendar days, today included); overdue is due before
   `asOf` (as the aged report: the due date itself is not overdue).
6. **The cash marker is a flag on the G/L account** (finance, country-neutral), not a list in settings, so it has a
   version history like every account change and the chart shows it. Packs do not mark accounts in this change; the
   Estonian pack could mark its 1000/1020 in a later version (a pack decision).
7. **The equity card adds `equity` + `result`** for the big figure (the unclosed result belongs to equity) and shows the
   result on its own line; the server also sends `liabilitiesAndEquity`. *Alternative:* the server sends the sum as its
   own member; chosen not to, to keep the five `BS` rows one to one.
8. **Partial months.** Balances as of a mid-month day read that month's journal lines (balance-projection BP15); the
   P&L month to date and the same month last year are two partial months. Bounded by a month's lines, not by history;
   a daily projection row could remove it later.
9. **The heading.** Chosen: the page heading stays *Queue* / *Töölaud* in this change, because nine approved e2e
   files sign in by waiting for the level-1 heading *Queue*; the panel is a region with its own level-2 heading.
   Recommended follow-up: rename the English page heading to *Home* (the Estonian *Töölaud* already reads "dashboard"),
   changing those e2e files with `villem-approved`.
