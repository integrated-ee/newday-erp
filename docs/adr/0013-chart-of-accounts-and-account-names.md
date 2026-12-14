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
   lower positions) and leaves out every later rename (A14). For a posting whose plan appended events, a rename
   committed concurrently with it that it did not conflict with is ordered by event position (sequence order), which
   is what the posting saw or could have seen; a plan without events is placed by transaction order (below). This works because accounts are event-sourced in finance; an account kept as a versioned record would need
   the same fold over its record versions. **Retried commands (#259) and explain (#270).** The fold is one shared
   helper (`AccountNameFold`, `AccountNameCutoff`), and explain and a retried command's `StepResult.AccountNames`
   (rebuilt from the logs on PostgreSQL) use the same cut-off, `AccountNameCutoff.ForStep`, for every explain target
   (entry, line, balance, document), with the plan-wide rule of spec kernel-ids-audit §3: the last event of this step
   or an earlier step of its plan; with none, the last event before the plan's first event; with no plan events, what
   was committed before the plan. The plans come from `IKernelHistory.FindPlanLogPositionsAsync`; explain asks only
   for the plans of postings that appended no events (a posting with events is cut off at its own last event).
   *Before a plan without events.* In memory plans commit one at a time, so it is the last log position at the
   plan's commit. PostgreSQL has no commit order of its own for a plan that appended nothing, so it places the plan by
   the transaction of its journal entries, in the order subscribers read the log (`tx_id`, then position): each
   account stream is folded up to the last version an earlier transaction appended (`PlanLogPositions.StreamsBefore`),
   and `Before` (the last event of an earlier transaction) places any other stream; called without streams, it gives
   position order only. The stream locks make `tx_id` order equal version order within a stream. **Known limit**
   (review m5, as narrowed by #270): that is exact when commits do not overlap; a rename of an account the posting did
   not read, by a transaction with a lower `tx_id` that committed after the posting decided (or was still in flight at
   its commit), counts as before it. The reference is the first result's names, taken from the decision snapshot.
   Storing a posting step's account names at commit would remove it (#767). The commit-time fallback, which cannot separate two commands committed
   at the same instant, remains only where the plan cannot be placed: a test double's history (the interface default
   finds no plan; an architecture test keeps every product implementation declaring it), explain on PostgreSQL under
   another tenant than the plan's (`plan_log.tenant` filter; only in a shared Development database), and a plan with
   neither events nor journal entries, which names no accounts.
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
