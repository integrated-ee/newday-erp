# ADR 0029: The balance projection and the G/L detail's keyset index

Status: accepted for #303 (spec `docs/specs/balance-projection.md`, BP1–BP60). Date: 2026-12-03. Amended by ADR 0040 (the key gains `closing`, #71).

**Context.** Villem, 2 Dec 2026: "a customer with 10 million entries over 10 years — can I still get the balance?"
Before this change every balance was `SUM(amount)` over every journal line up to its date, and every G/L detail page
sorted the period's lines across `journal_entry` and `journal_line`. Both grew with the history. The spec's open
questions 1–10 and 12 are followed as the test author chose them (monthly debit and credit rows, calendar months, the
four global dimension slots, "known at" subtracts later commits, primary ledger only, partial months from
`journal_line`, the backfill in the migration's transaction, no deletes, a separate rebuild). Decisions made in code:

1. **One table, kept in the commit.** `account_period_balance` (company, account, period, global_dim_1 … 4, debit,
   credit), unique `NULLS NOT DISTINCT` on the key, a second index on (company, period) for a month over every account.
   The commit batch adds the commit's primary-ledger lines to it in one `INSERT … ON CONFLICT DO UPDATE SET debit =
   debit + excluded.debit, …`, aggregated per key in C# first (one statement may not touch a row twice). The statement
   is the **last of the write batch**, after the journal and every other write of the batch, and lists the keys in one
   total order (account, month, slots with null first; texts as UTF-8 bytes, PostgreSQL's "C" order): two commits that
   touch the same rows lock them in the same order. The only writes after it are the record sinks', to rows of the
   records the commit holds exclusive advisory locks on, which no other commit can be waiting to write. So a commit
   waiting on a projection row holds nothing another commit waits on except projection rows taken in the same order:
   concurrent postings neither deadlock nor lose an update (BP40, BP41). It runs under the commit's advisory locks but
   needs no new ones: the row lock is the serialisation. A test hook (`KernelTestHooks.CommitBatch`) shows the batch's
   statements in order, and a test pins that the projection's write is last.
   Simulations, refusals and duplicates never reach the batch (BP5, BP6, BP52).
2. **The G/L detail index is its own table (spec open question 11, orchestrator's decision).** `journal_line_by_account`
   (company, account, posting_date, entry_id, line_no) is the primary key and the only index; it holds the primary-ledger
   lines and is written by the same statement that inserts the entry and its lines (a data-modifying CTE). `journal_line`
   is not altered or updated, so it stays append-only for every role (BP32). The table is derived, like the projection,
   but carries the append-only trigger of the ledger tables: it decides which lines balances and G/L pages read, so
   nothing but the kernel's insert may change it.
3. **A page is one index range per account.** PostgreSQL uses a row comparison as a scan's start only when no other key
   bounds the same column, so a page reads each account with `account = $a AND (posting_date, entry_id, line_no) >
   cursor` and one lower date bound (the cursor where it lies in the range, else the from date). Several accounts are
   read in turn from the cursor's, in one snapshot, until the page is full; one statement first finds which of them have
   lines in the range (one index probe each), so a page takes at most one round trip plus one per account with lines
   that it reaches, however many accounts the selector names. A page then costs about its own lines wherever the cursor
   is (BP31). Without an account list a page reads every account's range from the cursor, with the from date as a filter. The balance reads' partial months read their entries by posting date and then each entry's lines by primary key
   (an `OFFSET 0` lateral subquery keeps the account filter out of that scan, so it never goes through
   `journal_line(account)`, which spans the account's whole history): flat in buffers with fresh statistics at any
   history size (BP19), where joining back from the index table cost three buffers a line and let the planner hash-join
   all of `journal_line` on a small database.
4. **"Known at" on PostgreSQL** takes out the lines of the whole months whose entries committed after the instant, found
   through a new index `journal_entry (company, committed_at)`. The journal position reads `ORDER BY id DESC LIMIT 1`
   with the commit-time filter (the newest entries until one, along a new index `journal_entry (company, id)`), instead of
   `max(id)` over every entry.
5. **One statement per total.** Whole-month rows, the late lines taken out and the partial-month lines are one
   `UNION ALL` grouped by account, so they share one snapshot (BP42); a read batch keeps its REPEATABLE READ
   transaction. An account is listed when a side is positive or a partial-month line matched or one of its rows has both
   sides zero (zero-amount lines). Known limit: an account whose only lines in a whole month are zero-amount lines
   committed after "known at" is listed with zeros; the projection does not count lines.
6. **Both kernels read the same way.** `IKernelHistory`'s defaults compose every balance read from
   `ReadPeriodBalancesAsync` and the entry reads; the in-memory kernel keeps the projection in its commit, drops its own
   `SummarizeAccountBalancesAsync` and uses the defaults (the path `CountingKernelHistory` measures). The defaults find
   the entries committed after an instant by reading the newest entries in growing pages (1, 2, 4, …) until one
   committed by it, once per instant for a whole read batch; this assumes entry sequences follow commit order, which
   both kernels guarantee, and a scan that meets an entry committed after a newer one throws rather than give a wrong
   total. `ReadPeriodBalancesAsync`'s own default sums entries, so a history wrapper that does not forward it still
   answers.
7. **Migration 7** creates both tables and the index and fills them from the journal in the migration's transaction
   under the migration lock (two kernels starting together fill them once). It is written with `IF NOT EXISTS`; it
   refills the projection with `DELETE` then `INSERT … SELECT` and adds the index rows its lines lack with `INSERT …
   SELECT … ORDER BY` the key `ON CONFLICT DO NOTHING` (the index is append-only), so a database whose version number was
   set back (the upgrade tests do this) migrates again correctly. **Every kernel of the release before must be stopped
   before the upgrade, or `RebuildAccountBalancesAsync` run after it**: a kernel of the old code that commits while or
   after the migration runs posts lines without projection or index rows. Renumbering after another branch's migration
   is the array position plus `CurrentVersion`. `KernelSchema.MigrateToAsync(dataSource, version)` stops at a version,
   as test support.
8. **Rebuild.** `PostgresKernel.RebuildAccountBalancesAsync` rebuilds both derived tables. It takes `EXCLUSIVE` on the
   projection (writers wait at their projection write, readers do not). Before that, index rows that no primary-ledger
   line has (only a hand change makes them) are deleted with the append-only trigger lifted by `ALTER TABLE … DISABLE
   TRIGGER` inside the rebuild's own transaction: other sessions never see it off, and only the owner of the kernel's
   tables may do it (the deployment role; the app role is refused, BP34). A full repair is therefore an operator step:
   run as the app role, the rebuild still adds missing index rows and rebuilds the projection when there are no stray
   rows, and fails with 42501 before changing anything when there are. That lock on the index table comes before the
   projection's, so a commit that has written index rows finishes first rather than deadlock behind the rebuild. It then
   adds the index rows lines lack, deletes every projection row and inserts the `GROUP BY` of the lines; it returns the
   projection rows written. The in-memory `Replay()` now copies the journal, the audit trail
   (erased personal data hidden, as `Audit` shows it) and the committed plans and commands (a retry on the copy is a
   duplicate), and builds its projection from the journal.

**Consequences.** A balance as of any date reads at most one row per month and key plus its own month's lines; ten
years is 120 rows per key, so yearly roll-ups are not needed yet. A commit that posts writes one more statement and one
index row per primary line. The aged report's 200,000-item cap (#303's third part) and party balances wait for the
open-items read model (#251).
