# ADR 0030: The home key figures' read models are one row per company

Status: accepted for #403 (spec `docs/specs/home-key-figures.md`, HK1–HK98). Date: 2026-12-03.

**Context.** The home page's key figures must cost the same for a company with ten times the open items, bank entries
and journal lines (HK60 in memory, HK61 on PostgreSQL: buffers over the large company ≤ 1.5 × the small one's + 32). The
spec leaves the form of the open-items read model to the implementer ("Read cost": open amounts per company, side and
due date, kept in the commit; the bound is the contract). Two synchronous projections carry the figures that would
otherwise read every item or entry:

- `payments.open-amounts/{company}` (`OpenAmounts`, Payments): per side (receivables, payables) and due date, the
  number of owed items, their base remaining and the credits. The receivables and payables cards read this one row
  plus the open items posted after `asOf` (a range of the open item list index starting the day after `asOf`, normally
  empty for today).
- `bank.account-uncleared/{company}` (`BankAccountFigures`, Banking): per bank account, the open entries (unmatched or
  proposed) and how many of them have a standing proposal. The money card's uncleared counts and the work card's
  `bank-entries` (open − proposed) and `bank-proposals` counts read this one row.

**Decision: one row per company, not one per due date or per bank account.** A synchronous projection's key is a
function of the event's stream and the event only (`SyncProjection(category, events, key, fold)`), and the fold sees
the stream's state before and after. A finer key is not possible with today's events:

- `OpenItemSettled`, `OpenItemUnsettled` and `OpenItemReversed` carry neither the item's due date nor its side; only
  `OpenItemOpened` does. The key function cannot read the item's state, so it cannot route a settlement to a due-date
  row. The fold can (it sees the state), so the date lives inside the company's row.
- `BankEntryMatched`, `BankEntryUnmatched`, `BankEntryVoided`, `BankEntryPostingReversed` and
  `BankEntryProposalRejected` carry the entry id, not the bank account (only `BankEntryImported` and
  `BankEntryPostedToAccount` do). The bank account sits in the entry's state (`BankEntryImported.BankAccount`), which
  only the fold sees.

**Consequence: writers in one company serialise on these rows.** On PostgreSQL a synchronous projection row is
written like a stream: phase 2 takes an exclusive advisory lock on it and checks its version. Every command that opens,
settles, unsettles or reverses an open item of a company now takes the company's `payments.open-amounts` lock, and
every command that changes a bank entry takes the company's `bank.account-uncleared` lock. Two such commands of one
company commit one after the other. They only wait: the projection rows are folded with `Load()`, which records no
read, so they are not in the plan's read set and cause no re-decision or retry; phase 2 folds them again from the
committed state under the lock (`PostgresKernel.Project`). Locks are taken in key order, so there is no deadlock, and
there is no lock timeout, so a long import makes the others wait rather than fail. Companies never contend with each
other. The row's size grows with the distinct open due dates (open amounts) and the bank accounts with open entries
(uncleared), not with the items or entries; every fold rebuilds and re-serialises the whole row under the lock
(O(D log D) per event for D distinct open due dates). If lock-hold time ever shows up in a company, that is the reason
to move to alternative 1.

For a small company posting a few documents a minute this costs nothing measurable. It becomes a bottleneck only when
many agents post or match in one company at once (a bulk import of thousands of invoices, a statement of thousands of
lines matched in parallel); the existing per-company number series already serialise sales and purchase invoices.

**Alternatives considered.**

1. *A row per due date (open amounts) or per bank account (uncleared)*, keyed by the event. Needs the due date and side
   on the settlement events and the bank account on every bank entry event: event schema changes (new members, kept
   optional for stored events) in two modules. A later change can do it without changing the read: the row's form is
   the implementer's.
2. *Let the key function see the stream's state* (a kernel change to `SyncProjection`). Changes a kernel contract that
   multi-key projections (ADR 0018) and every module rely on; out of scope for #403.
3. *No read model; read the items and entries.* O(items) and O(entries): fails HK60 and HK61.

**Also decided in code.** The work card's two bank counts come from the uncleared row instead of a page of each bank
list. On PostgreSQL a 101-row list page opens 101 entry states. With a few thousand streams the planner reads the whole
`stream` table for the join (a hash join is cheaper than 101 index probes at that size), so the page cost grew with the
company (HK61 measured 225 buffers small, 790 large before this). The count the lists would page through is the same:
`bank-entry.list?status=unmatched` lists the open entries without a standing proposal and `bank-proposal.list` the open
ones with one (`BankReads.Status`, `BankReads.HasProposal`), which is exactly what the row keeps. The `inbox` and
`e-invoices` counts still read one page of their lists (their modules are not installed in the HK60 and HK61 data).
