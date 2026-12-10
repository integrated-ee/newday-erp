# ADR 0019: Reporting — journal reads with an "as known at" axis, and the chart behind coverage

Status: accepted for #88 and the first part of #95 (spec `docs/specs/slice-4/reporting.md`). Date: 2026-12-01.

Decisions made in code that the design doc and the spec do not spell out. The spec's open questions 1–14 are
followed as written; 15–21 were added while building it.

1. **One additive kernel read for reports.** `IKernelHistory` (and, passed through, `IExplainService`) gains
   `SummarizeJournalAsync` (totals per account: net, debit, credit), `FindJournalLinesAsync` (keyset-paged lines in
   journal order or in account, posting date, sequence, index order) and `JournalPositionAsync` (the highest entry
   sequence committed by an instant). One query type, `JournalLineQuery`, carries accounts, posting dates,
   `KnownAt`, global dimension slot values and a debit/credit side. Primary ledger only. No migration: the filter
   uses `journal_entry.committed_at`, which the commit already writes with the same instant as the audit record.
   The interface defaults read entries with `FindEntriesAsync` and commit times with `FindAuditAsync` (the in-memory
   kernel uses them); PostgreSQL overrides each with one grouped or bounded SQL query. `IExplainService`'s defaults
   throw `NotSupportedException`, so another explain implementation must opt in.
2. **Reports total through grouped reads, never per cell.** A run asks the kernel once per distinct (date range,
   dimension filters) and sums the picked accounts in memory; definitions, the chart, fiscal years and open items
   are read from committed state. Nothing reads the event store in a loop.
3. **The define handler checks coverage against a chart projection.** A pure handler cannot list a category, so the
   module folds `AccountCreated` and `AccountUpdated` into one synchronous projection row per company,
   `reporting.chart/{company}` (several event types in one projection, ADR 0017). Creating or changing an account
   therefore also writes this row, and two such commands in parallel conflict like two writers of one stream.
4. **The G/L detail cursor carries the running balance.** The cursor is base64url of the last line's position
   (account, posting date, sequence, index) and the account's running balance after it, so a page never re-reads
   the lines before it. A cursor is only checked for shape; a hand-made one can misstate the running balance of the
   page it starts, never the opening, debit, credit or closing totals.
5. **Routes come with the module.** `ReportingModule` is an `IHostedModule`; its routes read through the new
   `ContractEndpoints.ReadScopeOf`, the same read scope and read access check as `GET /records/...`.
6. **"Known at" is a commit timestamp, not an event position** (review of #88). The design doc's as-of axis says
   "the time an entry was recorded" and pictures it as an event position; reports filter on
   `journal_entry.committed_at`, the instant the kernel stamps on the commit (the same instant the audit record and
   explain show). It is a departure from the design doc, chosen because people name an instant ("March as it stood at
   close"), never a position. The price is a **late-stamp window**: a command is stamped just before it commits, so a
   read at instant T can miss an entry stamped before T whose commit finishes after the read. Two rules bound it: an
   explicit `knownAt` must be at least 5 seconds old (`report.known-at-too-recent`), and a run without one fixes its
   read instant when it starts and states it on the result and every cell, so explaining a cell later uses the same
   instant (an explanation may then include an entry that was in flight during the run; spec "Known limits").
7. **One snapshot per run.** `ReadJournalBatchAsync` (on `IExplainService` and `IKernelHistory`) takes every journal
   read of a run (the totals per distinct period and filter, a page of lines, the journal position); PostgreSQL runs
   them in one `REPEATABLE READ, READ ONLY` transaction, the defaults read them in turn. The G/L detail cursor also
   carries the first page's instant (item 4).
8. **Limits before recursion** (review of #88: a 4,000-character nested formula overflowed the stack). A formula is
   refused past 1,000 characters or 500 tokens before it is parsed, and past 32 levels of nesting while it is parsed
   (the parser stops one level over); the evaluation order and the chain depth (at most 32) are computed without
   recursion (Kahn's algorithm). A definition has at most 500 rows and 50 columns, checked first.
9. **Reading reports needs `reporting.read`**, a scope whose one pattern is `reporting.read` (no command has that name;
   permission sets grant it like a command pattern; the dev seed's Bookkeeping set has it). `reporting.admin` names
   `reporting.define-report` exactly, because `reporting.*` would overlap `reporting.read` and come with it.
