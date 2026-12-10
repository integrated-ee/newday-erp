# ADR 0040: Closing entries in the ledger and the handler's balance read

Status: accepted (docs/specs/year-end-close.md decision 18, approved with the spec). Date: 2026-12-05. Issue #71,
increment A. Amends ADR 0029 (balance projection): the projection's key gains `closing`.

**Context.** Year-end close posts an entry that moves the year's income and expense into equity. Reports must be able
to leave that entry out (the income statement of December is the same before and after the close) or count it (the
balance sheet and trial balance). Reads must stay flat in the history's size, as ADR 0029 requires. The closing handler
must read the year's balances per account and global slot, and that read must still hold when the plan commits, which
no existing `IReadContext` read covered.

**Decision.**
- *The mark.* `JournalEntry.Closing` marks a closing entry; `Reverse` keeps it. Only a command a module registers with
  `IModuleBuilder.ClosingEntries<TCommand>()` may post one (`kernel.closing-entry-not-allowed`, rule
  `closing-command`), and a closing entry posts to the primary ledger only (rule `closing-primary-ledger`). Explain
  shows the mark on `ExplainedEntry` and `ExplainedLine`.
- *Storage (kernel migration 15).* `journal_entry.closing boolean NOT NULL DEFAULT false` and the key column
  `account_period_balance.closing boolean NOT NULL DEFAULT false`. Both are constant defaults, so PostgreSQL rewrites
  no existing row. The unique key becomes (company, account, period, global_dim_1 … 4, closing), still `NULLS NOT
  DISTINCT`. The commit batch sorts its upserts with `closing` last (false before true) in ADR 0029's total order, so
  two commits still lock projection rows in one order. `RebuildAccountBalancesAsync` and the in-memory `Replay()` take
  the flag from the entry.
- *Reads.* `JournalLineQuery`, `EntryQuery`, `PeriodBalanceQuery` and `BalanceTarget` take a `ClosingEntries` mode:
  `Include` (default) sums both rows of a key, `Exclude` only `closing = false`, `Only` only `closing = true`. Partial
  months filter journal lines by their entry's flag. A read touches at most one more row per key and month than before
  (one closing row a year).
- *The handler's read.* `IReadContext.LedgerBalances(from, to, mode)` returns the non-zero net per (account, global
  slots) of the primary ledger, sorted, including the plan's earlier steps (the overlay). It is recorded as a
  `LedgerBalanceRead`; the audit trail stores from, to, mode, row count and the SHA-256 of the canonical rows. In
  phase 2 PostgreSQL re-queries it while holding the company's period calendar stream **exclusively**; every posting
  holds that stream shared (the period rule), so no posting commits between the re-query and the commit. If the rows
  differ, the plan is decided again. The in-memory kernel recomputes it at commit.

**Alternatives rejected.**
- *A separate closing projection table.* Two tables to keep replay-identical and to rebuild, for one row per key a year.
- *Filter closing entries only from journal lines.* Whole months come from the projection, so it would need the key
  anyway, or reports would read every line of a closed month.
- *Re-validate the balance read by a journal position instead of re-querying.* Any posting of the company would then
  refuse the close, even one to an unrelated balance sheet account; the exclusive lock is simpler and exact.

**Consequences.** A close stalls the company's postings for the length of its phase-2 transaction, once per close.
Every existing row reads as not closing, so reports and balances are unchanged until a closing entry is posted.

**Known limits.** When phase 2 finds a `LedgerBalanceRead` changed, the plan is decided again and, as for any changed
read, the period calendar key it locked is marked hot. For the hot window every posting of the company then takes its
locks first (lock-first planning) rather than deciding optimistically. This is accepted: it happens only when a close
races a posting, and the window is short.
