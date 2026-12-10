# ADR 0013: Chart of accounts — account names on journal lines, as of posting

Status: accepted for #220 and #227 (spec `docs/specs/chart-of-accounts.md`). Date: 2026-11-10.

Decisions made in code that the design doc and the spec do not spell out. The spec's open questions 1–6 are
followed as written.

1. **The ledger keeps numbers; names are read beside them.** No journal row, event or command changes. A
   journal line gets its account's name on the way out: `JournalLineOutcome.accountName` in command results
   and `ExplainedLineOutcome.accountName` in explanations (REST and MCP), both null when the account has no
   record (A16).
2. **The kernel asks the module that owns the chart.** The kernel is country- and module-neutral, so it does
   not know where accounts live. `IModuleBuilder.AccountNames<TState>(category, key, name)` lets one module
   (finance) say which stream holds an account of a company and how to read its name. A second registration, a
   category that is not an event-sourced projection, or a `TState` other than the category's state type is a
   catalog problem at startup. Without a registration, lines carry no names.
3. **Command results: the plan's state after the posting step.** `PlanRunner` names the accounts of a step's
   journal entries from its overlay right after the step, through `IStateView.Load`, which records no read: a
   name is shown, never decided on, so it adds no conflicts. Earlier steps of the plan are included (A15), and
   simulate and execute run the same code, so they show the same names (A12, A21). Names are carried on
   `StepResult.AccountNames`. A stored result returned for a duplicate carries the names of the first execution on
   both kernels (#259): the in-memory kernel keeps the step; PostgreSQL rebuilds it from the logs and folds the names
   from the account's events up to the step's cut-off (item 4, spec kernel-ids-audit §3), never from current state.
4. **Explanations: the account's stream as it stood when the entry was posted.** `ExplainService` reads the
   event history of every account on the page in one batch (`IKernelHistory.ReadStreamsAsync`, one
   `(category, key) IN (...)` query on PostgreSQL) and folds it up to the posting command's last event position,
   caching each name per account and cut-off. Callers that need only an amount (`ReadScope.BalanceAsync`, the
   default balance and account-line reads) set `ExplainRequest.NameAccounts = false` (not on the wire) and no
   account stream is read. That takes in a rename earlier in the same plan (same transaction,
   lower positions) and leaves out every later rename (A14). A posting that appended no events falls back to the
   account's events committed no later than the posting's audit time; **known limit** (review m5): that fallback
   orders by commit time, which cannot separate two commands of one transaction. A rename committed concurrently with a
   posting it did not conflict with is ordered by event position (sequence order), which is what the posting saw
   or could have seen. This works because accounts are event-sourced in finance; an account kept as a versioned
   record would need the same fold over its record versions. **Retried commands (#259).** The fold is one shared
   helper (`AccountNameFold`, `AccountNameCutoff`). The PostgreSQL kernel uses it to rebuild a retried command's
   `StepResult.AccountNames`, with the plan-wide cut-off of spec kernel-ids-audit §3: the last event of this step or
   an earlier step of its plan; with none, the last event before the plan's first event; with no plan events, the
   plan's commit time. That cut-off fixes the known limit above for retries; explain still uses the posting's own
   events and the commit-time fallback.
5. **Balances in one grouped read; journal lines newest first.** `IExplainService.AccountBalancesAsync` (one
   `GROUP BY account` query on PostgreSQL, `IKernelHistory.SummarizeAccountBalancesAsync`) gives a page of the
   chart its balances (A3). `IExplainService.AccountLinesAsync` pages an account's lines by entry sequence
   descending, then line index, with the cursor `{sequence}:{index}`, over
   `IKernelHistory.FindEntriesNewestFirstAsync` (one bounded `ORDER BY id DESC` read on PostgreSQL). Both
   interface members have defaults built on `ExplainAsync` / `FindEntriesAsync`, so other implementations keep
   working, more slowly.
6. **Balance "as of today" is the host's today** (spec open question 1): `ReadScope.Today`, which the REST read
   endpoints set from the host's `TimeProvider` (UTC date; the company's time zone comes with #225). Tests set it,
   so lines dated after it are shown to be left out of the list and record balance. The journal lines list shows
   every date. An unreadable journal-lines cursor is refused with `FormatException` (400), like other lists.
7. **The category is text with labelled options on the read side** (`asset`, …, `expense`, with en and et
   labels through `[Option]`), as other read views do for statuses; commands keep the `AccountCategory` enum.
8. **Lookups move to finance (#227).** Finance registers `account` (every account) and `posting-account` (not
   blocked, direct posting). Purchasing's own `account` lookup and `PurchaseReadNames.Account` are gone; a
   purchase line references `posting-account`. Payments keeps its `bank-account` lookup, which is narrower
   (asset accounts only).
9. **A journal line is not a record.** The account's related list has rows of entity `journal-line` with id
   `{sequence}:{index}`. The web app activates a related row only when a record type exists for its entity; a
   journal line row opens explain for that line instead (`{ kind: 'line', sequence, line }`).
