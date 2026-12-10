# Balance projection and indexed G/L detail paging

**Goal.** A company with ten years and ten million journal lines still gets any balance at once (Villem, 2 Dec 2026: "a
customer with 10 million entries over 10 years — can I still get the balance?"). Today every balance is `SUM(amount)`
over every journal line up to its date, and every G/L detail page sorts the period's lines across two tables. This
change keeps a **balance projection** (per company, account, global dimension values and calendar month: the debit and
credit movements) in the commit transaction of every posting, makes every balance read total whole months from it and
read journal lines only for the partial months at the ends of its range, and gives the G/L detail a keyset index that
matches its order, so a page costs its own lines.

**Status.** Draft by the test author, 2 Dec 2026; open questions carry your choices. Agents build from it; Villem
reviews it afterwards.

**Issues.** #303 (balance projection, indexed G/L detail paging; the aged report's part is under "Not in this change").
Builds on ADR 0003 (PostgreSQL kernel: ledger tables, triggers, append-only), ADR 0019 (reporting journal reads) and
`docs/specs/slice-4/reporting.md` (its "Known limits" name this issue). Amends reporting's "Not in this slice" (the
monthly balance projection).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** rows, values or
a typed error. Company A of the default test tenant, EUR, unless stated; accounts 1000 Bank, 1200 Receivables, 3000
Revenue, 3100 Other income, 4100 Salaries; amounts debit positive. "The lines say" means: the sum of the committed
primary-ledger journal lines that match, computed from the commands' results, never from the kernel's own reads.

## What it is

- **The projection.** One row per (company, account, global dimension 1–4 values, month), the month being the first
  day of the calendar month of the entry's posting date. A row holds `debit` (the sum of its positive lines) and
  `credit` (minus the sum of its negative lines), both at currency precision, both kept even when they cancel (a trial
  balance shows both). Only primary-ledger lines (`JournalLine.Ledger` null) count. A balance at any date D is the rows
  of the months before D's month plus the lines of D's month up to D: the opening of a period is the sum of the earlier
  months, its movements the months within it (open question 1).
- **Kept in the commit.** The kernel adds every committed entry's lines to their rows in the same transaction as the
  journal lines, so a read after `ExecuteAsync` sees them (read your writes). Simulate, a refused plan and a duplicate
  (retried) command write nothing. Concurrent commits to the same row all count (no lost update) and never fail each
  other (no deadlock or serialisation failure reaches the caller).
- **Reading it.** `IKernelHistory.ReadPeriodBalancesAsync(tenant, company, PeriodBalanceQuery)` returns
  `PeriodBalance(Account, Period, Global1..Global4, Debit, Credit)` rows (`Net` = debit − credit), filtered by accounts,
  a month range and global dimension values (`GlobalDimensionValue`, as `JournalLineQuery`), in ordinal account order,
  then month, then slot values (ordinal, null first).
- **Every balance read totals from it.** `SummarizeAccountBalancesAsync` (and so `IExplainService.AccountBalancesAsync`,
  the chart of accounts' `account.list` and aged reports' control-account balances), `SummarizeJournalAsync` and
  `ReadJournalBatchAsync` (and so the trial balance, income statement, balance sheet, saved definitions and the G/L
  detail's opening, debit, credit and closing): whole months from the projection, journal lines only for the partial
  month at each end of the range. A range that starts on the first or ends on the last day of a month has no partial
  month at that end. Lines of the partial months are read from `journal_line`, the only copy of the amounts besides
  the projection (open question 6). On PostgreSQL a read takes the rows and the lines from one snapshot.
- **"Known at".** The projection has no commit-time axis. A read known at T totals the rows and the partial-month lines
  and takes out the lines in its range whose command committed after T (open question 4). The journal position of a
  batch reads the newest entries until one committed by T.
- **The interface defaults are the in-memory kernel's path.** `IKernelHistory`'s defaults compose the balance reads
  from `ReadPeriodBalancesAsync` and the entry reads (`FindEntriesAsync`, `FindEntriesNewestFirstAsync`,
  `SummarizeEntriesAsync`, `FindAuditAsync`); the in-memory kernel keeps the projection and uses those defaults.
  PostgreSQL overrides each with SQL. `CountingKernelHistory` (in `NewDay.Kernel.Testing`) counts what the defaults
  touch.
- **Rebuild.** The in-memory kernel's `Replay()` builds the projection from the journal; PostgreSQL's
  `RebuildAccountBalancesAsync()` rewrites table `account_period_balance` (columns `company`, `account`, `period`,
  `global_dim_1` … `global_dim_4`, `debit`, `credit`) from `journal_line` and returns the rows written. The journal is
  the truth: a rebuild repairs any row. On PostgreSQL it rebuilds the G/L detail index table too.
- **G/L detail paging.** The keyset read `FindJournalLinesAsync(…, JournalLineOrder.AccountDate, limit, after)` (account,
  posting date, sequence, index) is driven by an index in that order, so a page reads about its own lines wherever the
  cursor is (open question 11). On PostgreSQL the index is the table `journal_line_by_account` (company, account,
  posting date, entry id, line number), one row per primary-ledger line, written with the line (ADR 0029). It always
  holds exactly the primary-ledger lines of `journal_line`, and it is append-only for the role the server runs as. Every
  account a page reaches, not only the cursor's, starts at the period's first date.
- **Migration.** Kernel schema 7 creates the projection, fills it from the journal lines and adds the G/L detail
  index, in the migration transaction under the migration lock (ADR 0003 item 11), on a database that already holds
  books (the local dev database migrates at start). The ledger tables stay append-only afterwards.
  `KernelSchema.MigrateToAsync(dataSource, version)` migrates up to a given version only, so a test can start from the
  schema the release before wrote (`CurrentVersion − 1`).

## 1. The projection's rows (both kernels)

| # | Given | When | Then |
| --- | --- | --- | --- |
| BP1 | — | Post 15 Mar 2026: 1000 +100.00, 3000 −100.00 | Right after the commit: rows (1000, Mar 2026, debit 100.00, credit 0) and (3000, Mar 2026, 0, 100.00) |
| BP2 | — | One March entry: 1000 +50 SALES, −20 SALES, +30 ADMIN, +5 (none), +7 SALES/P1 (slot 2), 3000 −72; another: 1000 +10 SALES, 3000 −10 | 1000: none 5/0; ADMIN 30/0; SALES 60/20 (net 40, the credit is not netted into the debit); SALES/P1 7/0. 3000: 0/82. A read for slot 1 SALES gives SALES and SALES/P1; for SALES and slot 2 P1 only SALES/P1 |
| BP3 | — | Entries on 31 Jan, 1 Feb, 31 Dec 2026, 1 Jan 2027, 29 Feb 2028 | Five months per account, in month order |
| BP4 | — | An entry with primary 1000 +100 / 3000 −100 and IFRS 1000 +90 / 3000 −90; an entry with IFRS lines only | Rows and balances hold the primary 100.00 only |
| BP5 | January to June 2026 open, February closed, a March posting | Simulate a March posting; execute a plan whose second step posts into February; post into February | The simulation succeeds; both executions are refused; no row changes (design rule 3) |
| BP6 | — | The same command (same id) twice | A duplicate; March holds 100.00, not 200.00 |
| BP7 | Companies A and B of one tenant | A posts 100.00, B 7.00 to 1000 in March | Each reads only its own rows and balance |
| BP8 | — | Ten lines of 0.10; three of 9 999 999 999.99; 1000 +0.01 and −0.01 in one month | 1.00 exactly; 29 999 999 999.97 exactly; a row with debit 0.01 and credit 0.01 (kept) |
| BP9 | Rows over three years, two slots, a parallel ledger, two companies | Rebuild (in memory `Replay()`; PostgreSQL `RebuildAccountBalancesAsync`) | Identical rows for both companies (replay = state). On PostgreSQL, after rows and lines were changed by hand (triggers off), the rebuild makes every row the sum of the lines again and returns 240 for 120 months × 2 accounts |
| BP10 | Rows January to April on 1000, 1200, 3000 with SALES, ADMIN, none, SALES/P1 | Read [1000] February–March; slot 1 SALES; SALES and P1; [3000, 1200] to February; SALES and ADMIN in slot 1; account 9999 | Exactly the rows the lines say for each filter; none for the contradiction and the unknown account |

## 2. Balance reads total from it

| # | Given | When | Then |
| --- | --- | --- | --- |
| BP11 | Postings on 5, 31 Jan; 1, 15, 28 Feb; 10, 31 Mar 2026, committed out of date order | `SummarizeAccountBalancesAsync` for 1000, 1200, 3000, 9999 as of 4 Jan, 5 Jan, 31 Jan, 14 Feb, 15 Feb, 28 Feb, 1 Mar, 31 Mar, 30 Apr and no date | What the lines say (1000: 600.00 on 14 Feb, 1500.00 on 28 Feb, 1425.00 on 31 Mar); accounts without lines up to the date are left out (none as of 4 Jan) |
| BP12 | BP11 | `SummarizeJournalAsync` over ranges inside a month, across month ends, on month boundaries, open at either end; slot 1 SALES or ADMIN; debit or credit only; contradictory slots | What the lines say; contradictory slots give nothing; 1000 in February: net 1200.00, debit 1200.00, credit 0 |
| BP13 | January postings at T1, T2; at T3 postings dated 10 Jan 2026 and 5 Mar 2026 | Totals known at T2, T2 + 30 min, T3 − 1 tick, T3 over four ranges | The later postings count only from T3 on, although the January row already holds the 10 Jan one; 1000 to 31 Mar known at T2: 120.00 |
| BP14 | BP11, then a posting after instant I | `ReadJournalBatchAsync`: totals to 28 Feb, of March, to 31 Mar, and the position, all known at I | The totals the lines say at I; the position is the sequence of the last entry committed by I |
| BP15 | 2026–2035: each month 1000 +100 (5th), +10 (12th), 1200 +1 SALES (19th), 1000 −5 (26th), against 3000; 480 entries | 1000 as of 15 Dec 2035; 1000, 1200 and 3000 as of 31 Dec 2035, of all time and 28 Feb 2031 (interface defaults, counted) | 12 605.00 from at most 120 projection rows and only the entries of 1–15 Dec 2035 (two); at a month end or of all time rows only (≤ 120 per key), no journal entry |
| BP16 | BP15 | Totals of 1000 and 3000 (also 1200 SALES; also debit only) from 10 Mar to 20 Jun 2035 | What the lines say, from at most 2 × 120 rows per account and entries dated in March or June 2035 only |
| BP17 | BP15 at instant T; then three postings dated 2028 | 1000 to 15 Dec 2035 known at T; a batch of it, of 30 Nov 2035 and the position at T | 12 605.00 and 12 495.00; position = the 480th entry; at most 120 (2 × 120) rows; entries only of 1–15 Dec 2035 and the three late ones, plus at most 16 for the position |
| BP18 | PostgreSQL: 100.00 on 1000 on the 10th of every month 2026–2035 (12 000.00 as of 15 Dec 2035) | Change by hand, triggers off: the March 2026 line +1000; the May 2030 row's debit +7; the 10 Dec 2035 line +3 | The balance stays 12 000.00 (whole months come from the projection), becomes 12 007.00 (the row is read), then 12 010.00 as of 15 Dec and 11 907.00 as of 9 Dec (the partial month's lines are read); totals known at now read the same |
| BP19 | PostgreSQL: 24 and 96 months of 500 lines a month on 1000 (5 entries of 100 lines), same December | 1000 as of 12 Dec 2026; totals known at now; a trial balance batch for December | 11 700.00 and 47 700.00; the buffers the read's statements touch (`pg_stat_statements`) over 96 months are at most 1.5 × those over 24 months + 32 (summing every line grows about tenfold) |

## 3. Reports and lists

Givens: the reporting framework chart (`docs/specs/slice-4/reporting.md`) with fiscal years 2026–2035; every month 5th
Bank +1000.00 / Revenue −1000.00 (SALES) and 20th Salaries +300.00 (ADMIN) / Bank −300.00 (240 commands). Keys: (1000),
(3000, SALES), (4100, ADMIN). A run may read at most (distinct periods of the run) × 120 rows per key and, beyond its
partial months, at most 16 entries (the journal position).

| # | Given | When | Then |
| --- | --- | --- | --- |
| BP20 | Ten years | `TB` March 2035; `TB` 10 Mar–20 Jun 2035; `IS` April 2035; `BS` to 30 Apr 2035 | Bank opening 77 000.00, debit 1000.00, credit 300.00, net 700.00, closing 77 700.00, every cell as the lines say; IS Revenue 1000.00 / YTD 4000.00, Salaries 300.00 / 1200.00; BS Bank 78 400.00, prior year 70 000.00, balanced. Within the bound; the mid-month TB reads entries of March and June 2035 only |
| BP21 | Ten years | `account.list` with today 15 Dec 2035 | Bank 84 300.00, Revenue −120 000.00, Salaries 35 700.00; at most 120 rows per key and entries of 1–15 Dec 2035 only |
| BP22 | Ten years | G/L detail of 1000 for March 2035; for 10 Mar–20 Jun 2035 | Opening 77 000.00, lines +1000.00 (78 000.00) and −300.00 (77 700.00), closing 77 700.00; the wide one's opening and closing as the lines say; entries of the period's months only |
| BP23 | Ten years on PostgreSQL | `TB` March 2035, `BS` to 30 Apr 2035, G/L detail of 1000 for March 2035, known at the end | The in-memory results |

## 4. G/L detail paging

| # | Given | When | Then |
| --- | --- | --- | --- |
| BP30 | Lines on several accounts, two lines of one account in one entry, several entries on one date, entries committed out of date order, another company, a later commit | Page `FindJournalLinesAsync` in AccountDate order with limits 1, 2 and 7, each page after the last line of the one before; with slot 1 SALES; known at before the later commit | Every matching line once, in account, posting date, sequence, index order (both kernels) |
| BP30a | Lines 1000 on 5 Mar, 3000 on 10 Feb and 3000 on 6 Mar 2026 (each against 0100) | Every account, 1–31 Mar 2026, pages of 1 line | 0100 (5 Mar), 0100 (6 Mar), 1000 (5 Mar), 3000 (6 Mar); never 3000 on 10 Feb: an account after the cursor's still starts at the period's first date (review M1) |
| BP31 | BP19's 24 and 96 months | A page of 100 lines of 1000 over the whole history after a cursor in December 2025 | The 100 lines after the cursor; buffers over 96 months at most 1.5 × those over 24 + 32 (sorting the period for every page grows about tenfold) |
| BP32 | A database at `CurrentVersion − 1` (the release before) holding 30 months of books of two companies, with dimensions and parallel-ledger lines | Two kernels start on it at once (migrate on first use) | Schema current; the projection equals the line sums for both companies; the projection and `journal_line_by_account` were filled once (every row inserted once and none deleted, by `pg_stat_user_tables` once the sessions have ended); balances and G/L detail pages as the lines say; a new posting adds to its row; `UPDATE journal_line` is still refused |
| BP33 | PostgreSQL: lines of two companies, dimensions and parallel-ledger lines; one `journal_line_by_account` row deleted and a bogus one added by hand (triggers off) | `RebuildAccountBalancesAsync` | The index holds exactly the primary-ledger lines again (none missing, none extra); balances and the G/L detail page of 1000 as the lines say (review M2) |
| BP34 | A database migrated by its owner; the server's app role | As the app role: insert a `journal_line_by_account` row; UPDATE, DELETE, TRUNCATE it; disable its triggers; drop it | The insert is allowed (every posting does it); UPDATE and DELETE are refused `23001` by the append-only trigger; TRUNCATE is refused; disabling the trigger and dropping the table are refused `42501` |

## 5. Concurrency (PostgreSQL)

| # | Given | When | Then |
| --- | --- | --- | --- |
| BP40 | — | 8 writers × 15 commands post to 1000 (none and SALES) and 3000 in March 2026 at once | All 120 commit; every row and balance is the exact sum (no lost update) |
| BP41 | — | 8 writers × 15 commands, each posting a March and an April entry on 1000, 1000 SALES and 3000; half list April first and the lines in the other order | All commit with exact totals, and `pg_stat_database.deadlocks` for the database does not move (so no deadlock was retried away inside the kernel either); the counter is first shown to move with one deliberate deadlock (review M3) |
| BP42 | — | One writer posts 150 entries 1000 / 3000 over January to March while readers read balances and totals as of 15 Feb | 1000 + 3000 is 0 in every read: rows and partial-month lines come from one snapshot |

## 6. Corrections and periods (both kernels)

Givens: January to June 2026 open. `ledger-test.post-document` D1 posts 1200 +500.00 (slot 1 = D1) / 3000 −500.00;
its reversal posts the negated lines on the first open date on or after D1's date.

| # | Given | When | Then |
| --- | --- | --- | --- |
| BP50 | D1 on 10 Mar | Reverse D1 (March open) | March: 1200 D1 500/500, 3000 500/500; balances 0; March totals of 1200: net 0, debit 500.00, credit 500.00 |
| BP51 | D1 on 10 Mar, March closed | Reverse D1 | Dated 1 Apr: March's rows unchanged, April gets the negated lines; 1200 as of 31 Mar 500.00, as of 1 Apr and 30 Apr 0 |
| BP52 | A March posting, March closed | Simulate and execute a posting into March | Both refused `period.closed`; no row changes |
| BP53 | D1 on 10 Mar, an April posting of 5.00, March closed and reopened | Post 1000 +70.00 on 20 Mar | March's rows grow; 1000 as of 31 Mar 70.00, 30 Apr 75.00; 3000 as of 31 Mar −570.00 |
| BP54 | March soft-closed allowing `balance-test.post` | That posting; a `ledger-test.post-document` into March | The first moves March's rows; the second is refused and moves nothing |

## 7. Invariants (property-tested)

| # | Property |
| --- | --- |
| BP60 | Over random postings (two companies, two years, two dimension slots, parallel-ledger lines), plans with a refused step, retries, simulations and closes and reopens of months, on both kernels: the projection equals the sum of the journal lines for every company, account, dimension values and month; account balances at random dates and journal totals over random ranges, slots, sides and "known at" instants equal the line sums; a simulation changes no row; a retry is a duplicate; the rebuilt projection reads the same; on PostgreSQL `journal_line_by_account` holds exactly the primary-ledger lines, live and after the rebuild |

Also: every balance read stays within its bound (BP15–BP17, BP20–BP22 in memory; BP18, BP19 on PostgreSQL), and the G/L
detail page within its own (BP31).

## Not in this change

- **The aged report past 200,000 items** (#303's third part). It needs a read model of open items with their history
  (an item open at D may be settled now), which is the open-items per-party read model of #251, built on another
  branch. The aged report's control-account balances already read through `AccountBalancesAsync`, so they use the
  projection from this change on.
- Party balances (`SummarizePartyBalancesAsync`, customer and vendor balances) still sum lines; the open-items read
  model (#251) is their projection.
- Explaining a cell or a balance lists its lines and stays O(lines) by nature (truncated as today).
- Yearly roll-up rows (a ten-year read is ≤ 120 rows per key now), dimension sets beyond the four global slots, and
  parallel ledgers in the projection (open questions 1, 3, 5).
- Performance targets in time (reporting's "trial balance over 1 M lines in under 1 s"): the tests bound what a read
  touches, not its duration.

## Known limits

- A read known at an instant long ago (March "as it stood at close", read in December) takes out every line in its
  range committed since then, so its cost grows with what committed after that instant (open question 4).
- Migration 7 fills the projection in the migration transaction; on a database with millions of lines the first start
  after the upgrade takes as long as one `INSERT … SELECT … GROUP BY` over the journal (open question 7).
- Migration 7 also fills `journal_line_by_account` with one row per primary-ledger line: on a large journal that is a
  second full copy of the line keys, written in the same transaction, and the table grows with every posting. Postings
  made while it runs wait on the migration lock; a kernel of the release before that keeps posting during or after the
  upgrade writes lines without index rows or projection rows. So stop every kernel before upgrading, or run
  `RebuildAccountBalancesAsync` once the old kernels are gone.

## Open questions (with the test author's choices; the orchestrator decides)

1. **Movements, not running balances.** A row holds the month's debit and credit; the opening is the sum of the
   earlier rows. Chosen, because a back-dated posting then touches one row and concurrent postings to different months
   never meet. A running opening per row would make a read O(1) rows but a posting into 2016 would update every later
   row. The bound pinned is "≤ 120 rows per key for ten years"; yearly roll-ups can come later.
2. **Calendar months, not the company's accounting periods.** Periods are optional, can be reopened and need not be
   months; the calendar month is deterministic. A 4-4-5 calendar still reads correctly (partial months from lines).
3. **The key is the four global dimension slots.** Reports filter by global dimensions only (reporting open question
   9); the dimension set id and the party are not in the key.
4. **"Known at" subtracts later commits** rather than adding a commit-month axis to the key. Chosen for simplicity:
   a run without an explicit `knownAt` (its own read instant) subtracts nothing in practice. Alternative: key rows also
   by commit month, which bounds old "known at" reads too, at the cost of more rows per key.
5. **Primary ledger only.** Parallel ledgers are reserved and unused; the ledger joins the key when they arrive.
6. **Partial months are read from `journal_line`.** No second copy of amounts besides the projection, so the ledger
   tables stay the truth and BP18's hand changes show exactly what a read reads.
7. **The backfill runs in migration 7's transaction** (atomic with the schema change, under the migration lock, so two
   kernels starting together fill it once: BP32). Alternative: build it on first use like a new list index (ADR 0015),
   which keeps migrations short on very large databases.
8. **How the bounds are measured.** In memory: the interface defaults over `CountingKernelHistory` (rows returned,
   entries returned or covered). On PostgreSQL: buffers touched (`pg_stat_statements`, a container of its own) at two
   history sizes, and BP18's hand changes. Both measure what a read touches, not time, so they do not flake on a slow
   machine.
9. **A run may read up to 16 entries outside its partial months** for the journal position (it reads the newest
   entries until one committed by the instant).
10. **Rows are never deleted** by commits (a row whose movements cancel keeps both sides); only a rebuild drops a row
    no line has. The projection table has no append-only trigger: it is derived and rebuildable.
11. **The G/L detail index** needs company, account and posting date in one index next to the entry id and line
    number; `posting_date` lives on `journal_entry`. Decided (orchestrator, ADR 0029): an index table
    `journal_line_by_account` written in the commit, so `journal_line` is not altered and stays append-only for every
    role (BP32). Review of #303: the table is append-only for the app role too (BP34), must equal the primary-ledger
    lines at all times (BP60) and is rebuilt with the projection (BP33).
12. **`RebuildAccountBalancesAsync` is separate from `RebuildProjectionsAsync`**: its source is the journal, not the
    event log.
