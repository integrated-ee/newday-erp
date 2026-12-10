# Chart of accounts — list, record, account names in journal lines, account lookups

**Goal.** A person can see the company's chart of accounts, open an account, see its balance and the
journal lines behind it, and create, rename or block an account. Every journal line the app shows
(simulate preview, posted document records, explain) names its account: `1200 Nõuded ostjate vastu`,
not `1200` alone. Pickers that choose an account come from finance, not from whichever module needed
one first.

**Status.** Draft by the test author, 10 Nov 2026, from the orchestrator's decisions on #220 and #227.
Agents build from it; Villem reviews it afterwards and changes become follow-up issues.

**Issues.** #220 (raised by Villem while trying Slice 1: the simulation showed account numbers only, and
the chart of accounts was nowhere in the app) and #227 (purchasing's `account` lookup becomes finance's
`posting-account`, next to a general `account` lookup).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then**
events, rows, values or a typed error (`code`, field). Amounts in EUR, debit positive. Company EE with the
Estonian pack (accounts 1200 *Nõuded ostjate vastu*, asset, no direct posting; 2100 *Võlad tarnijatele*,
no direct posting; 3000 *Müügitulu*; 2410 *Käibemaks*; 1210 *Ebatõenäoliselt laekuvad nõuded*), customer C
(DOMESTIC), and SI-1 = spec V1 (1200 debit 434.00, 3000 credit 350.00, 2410 credit 84.00) unless stated.

## What it is

- **Read surface (finance, ADR 0008).** Query `account.list` (entity `account`), record `account`
  (id = the account number, stream `finance.account/{company}:{no}`), query `account.journal-line-list`
  (filter `account`), lookups `account` and `posting-account`. Names in `FinanceReadNames`.
- **Screens are data.** Finance ships the grid view `account.list`, titled *Chart of accounts* /
  *Kontoplaan*. The sidebar and the command palette (Ctrl+K) list grid views, so it is in the navigation
  and found by "chart of accounts" or "kontoplaan". Forms for `account.create` and `account.update` are
  generated from the command metadata.
- **The ledger stays numbers only.** Journal lines in the kernel and in the database keep the account
  number; names are added on the read side when a line is shown. No ledger row changes.

## 1. The list

| # | Given | When | Then |
| --- | --- | --- | --- |
| A1 | Company with its chart, nothing posted | `account.list` | One row per account of the company, ordered by number (ordinal), each with `id` (= number, hidden), `no`, `name`, `category` (`asset`, `liability`, `equity`, `income`, `expense`), `blocked`, `directPosting` and `balance` (*Balance* / *Saldo*, money) 0.00; every column and category labelled in en and et. Accounts of another company are not listed |
| A2 | SI-1 posted | `account.list` | `balance` 1200 = 434.00, 3000 = -350.00, 2410 = -84.00; every other account 0.00. Balance = the sum of the account's primary-ledger journal lines with posting date up to and including today |
| A3 | Any number of accounts | `account.list`, one page | The balances of the page come from **one** batched ledger read (`IExplainService.AccountBalancesAsync`, one grouped SQL query on PostgreSQL); no per-row explain or query |
| A4 | More accounts than the page size | `account.list` with `limit` and then `after` = the returned cursor | Pages follow each other in number order without gaps or duplicates, like the other lists (`QueryPaging`, default 100, at most 500) |
| A5 | 1210 blocked with `account.update` | `account.list` | 1210 `blocked` true; 1200 and 2100 `directPosting` false; the others true |

## 2. The account record

| # | Given | When | Then |
| --- | --- | --- | --- |
| A6 | SI-1 posted | `GET /records/account/1200` | Stream `finance.account/{company}:1200`, the account's version, values `no` 1200, `name`, `category` asset, `directPosting` false, `blocked` false, `balance` 434.00 (the same figure as the list and as explain of the account's balance). Record label *G/L account* / *Pearaamatukonto*, title `name`, number `no`. Unknown number or another company's account → 404 `record.not-found` |
| A7 | 1210 created, renamed, then blocked | History tab | Three changes, oldest first: `account.create`, `account.update` (name before → after), `account.update` (blocked false → true), each with actor and time. Blocking is a field change with history, not a separate kind of record |
| A8 | Several entries on an account | The record's related list *Journal lines* / *Kanderead* (`account.journal-line-list`, filter `account` = the number) | The account's journal lines, newest posting first (entry sequence descending, then line index), each with `postingDate`, `documentNo`, `description`, `debit`, `credit` (one of them zero); paged with `limit` and `after` without gaps or duplicates. The sum of debit minus credit over every page = the record's balance (drill-down from the balance) |
| A9 | The record | Actions | *Edit* / *Muuda* runs `account.update`, prefilled with the number (`$self`), `name`, `category`, `directPosting`, `blocked` and `expectedVersion` = `$version`; a stale version → `account.version-conflict` (`expectedVersion`) |

## 3. Create and change

| # | Given | When | Then |
| --- | --- | --- | --- |
| A10 | The chart of accounts list | *New* (the `<entity>.create` convention, ADR 0009 item 10) | `account.create` form from metadata; saved, the account is in the list in number order. `account.update`'s `no` is a picker of the `account` lookup |
| A11 | `admin@dev` (setup.admin) and `accountant@dev` | Read the list and a record; run `account.create` / `account.update` | Both read (reading needs a role in the company, not a scope). The accountant's command is refused 403 `auth.missing-scope` with rule `setup.admin`; the contracts name `setup.admin` for both commands, so the web app hides *New* and *Edit* from the accountant |

## 4. Account names in journal lines

| # | Given | When | Then |
| --- | --- | --- | --- |
| A12 | Customer C | Simulate V1 | Every journal line carries `accountName`: 1200 *Nõuded ostjate vastu*, 3000 *Müügitulu*, 2410 *Käibemaks*. Execute returns the same lines with the same names (K3) |
| A13 | SI-1 posted | `POST /explain` of document SI-1, of one line, of 1200's balance | Every explained line carries `accountName`; the record's journal section and the explain panel show `1200 Nõuded ostjate vastu` |
| A14 | SI-1 posted, then `account.update` 1200 name *Ostjate nõuded* | Explain SI-1; the list; the record; simulate a new invoice | SI-1's lines still read *Nõuded ostjate vastu* (the name of the account version current when the entry was posted: a rename never rewrites what was posted); the list and the record read *Ostjate nõuded*; the new simulation reads *Ostjate nõuded* |
| A15 | — | One plan: `account.update` 3000 name *Teenuste müük*, then `sales.post-invoice` | The simulation and the posted entry both name 3000 *Teenuste müük*: the version current at the posting includes the plan's earlier steps |
| A16 | A line on an account number that has no account record | Simulate or explain it | `accountName` is null; the line shows the number only |

On the wire, `accountName` is a new member of `JournalLineOutcome` (command results, REST and MCP) and of
`ExplainedLineOutcome` (`POST /explain` and the MCP `explain` tool). The kernel's `JournalLine` is unchanged.
The web app shows `{account} {accountName}` in `JournalLinesTable`, the record's journal section and the
explain panel.

## 5. Account lookups (#227)

| # | Given | When | Then |
| --- | --- | --- | --- |
| A17 | The chart, 1210 blocked | `GET /lookup/account` | Every account in number order, id = label = number, detail = name, blocked and no-direct-posting accounts included; `q` matches number or name, case-insensitive |
| A18 | Same | `GET /lookup/posting-account` | Only accounts that are not blocked and allow direct posting (no 1200, 2100, 1210); same shape. Unblocking 1210 brings it back |
| A19 | The installed modules | Build the catalog and contracts | Finance registers `account` and `posting-account`; no other module registers either; a purchase line's `account` references `posting-account` (it was purchasing's own `account` lookup) |

## 6. Invariants (property-tested)

| # | Given | When | Then |
| --- | --- | --- | --- |
| A20 | Random balanced postings over a small chart | Read the list, every account's record and its journal lines (all pages) | For every account: list balance = record balance = sum of its journal lines = explain's balance of the account |
| A21 | Random sequences of sales invoices and renames of 1200, 3000 and 2410 | Explain every posted entry | Every line names its account as it was named when the entry was committed; later renames change nothing shown on posted lines; simulate and execute of each invoice show the same names |

## Not in this change

Explain from the balance amount itself (the related list is the drill-down for now); a general ledger
list across all accounts; account names in exports and reports; dimension and party columns on the account's
journal lines; references from posting group, tax category and payment setup commands to the `account` or
`posting-account` lookups (follow-up).

## Open questions (decided here; Villem may change them)

1. **Balance "as of today".** Lines with a posting date after today (the server's UTC date) are not in the
   list's and record's balance but are in the journal lines list. Not tested yet: reads have no clock seam,
   and a fixed future date would make the test expire. Alternative: all lines, whatever their date.
2. **Newest first = posting order** (entry sequence descending), as Business Central sorts G/L entries by
   entry number. A back-dated entry posted last is at the top. Alternative: posting date descending.
3. **Debit-positive balances.** Income and liability accounts show negative balances (3000 = -350.00), as in
   explain and Business Central. Alternative: show credit balances as positive with a debit/credit column.
4. **Which version names a posted line.** The account as it stood when the entry was committed, including the
   plan's earlier steps (A15). Simulate uses the same rule, so simulate equals execute.
5. **No grouping in the navigation.** The sidebar lists grid views in module order, so *Kontoplaan* comes first
   (finance registers before sales). Grouping by area (Finance, Sales, Purchases) is a separate UI change.
6. **`posting-account` is direct posting only.** Control accounts (1200, 2100) are never offered on a document
   line; payment setup accounts may point at the same lookup later (follow-up).
