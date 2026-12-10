# ADR 0039: Explain a balance by cost object or by command

Status: accepted (orchestrator's ruling on #515). Date: 2026-12-05. Spec docs/specs/manufacturing.md errata E89 and
E90, docs/specs/production-web.md PW-E30. Replaces production-web decision 6's "read the ledger once per request".

**Context.** `production.wip-reconciliation` compared each order's cost stream with its WIP lines by reading the whole
WIP account through explain on every call, capped at `MaxLedgerPages`. E89 requires a page to read only its own orders'
ledger, however long the account's history. The ledger side must include WIP lines that any module posts with an
order's production reference, not only Manufacturing's.

**Decision.** `BalanceTarget` and `EntryQuery` gain an optional `CostObject`. With it, only the lines carrying that cost
object count. The in-memory kernel filters lines. Postgres adds the condition to its entry SQL and reads it through the
partial index `journal_line_cost_object` on `(cost_object_kind, cost_object_id)` (kernel migration 14, a schema index
only). The reconciliation explains (WIP account, the order's reference) once per order on the page, with `MaxEntries` 1.
It uses the explanation's amount and entry count. An order with more entries than `MaxLedgerPages` × 1,000 is refused
`production.wip-reconciliation-too-large` with args `order` and `account` (E90). The filter is optional, so existing
callers and the REST/MCP explain contract stay compatible.

**Decision (E86 and E93, #515 review).** `BalanceTarget` and `EntryQuery` also gain an optional `CommandId`: only
the entries that command posted count. PostgreSQL adds `($13::uuid IS NULL OR e.command_id = $13)` to its entry
conditions and reads it through the existing `journal_entry_command` index; the in-memory kernel compares
`PostedEntry.CommandId`. The production costing worker uses it after each command outside manufacturing: one explain
per fixed-rule expense account, of that command's lines, gives the months to re-read. It replaced a "newest line seen"
mark per account, which missed lines that commit out of entry-id order (ids are taken at insert, commits run
concurrently). Explain also reads its page first and, when the page holds every matching entry (first page, not
truncated), totals it in memory rather than running the aggregate as well, so a small explanation reads each entry once.

**Alternatives rejected.**
- *A kernel projection of balances per cost object, kept in the commit.* It has the same read cost per order, but it is
  new state to keep replay-identical and to build for existing databases. The index gives the same O(page) read from
  the journal itself.
- *A module projection from Manufacturing's events.* It would miss WIP lines that other modules post with an order's
  reference (E89's exactness guard).

- *For E86: keep the "newest seen" mark and re-read a window behind it.* Any fixed window can still miss a slow
  commit; the command filter is exact and costs one indexed read per expense account.

**Consequences.** A page reads O(the entries of its orders). Unreferenced WIP lines are never read, so they have no row
or total in the reconciliation; showing them is a follow-up.

**Deployment.** Migration 14 builds `journal_line_cost_object` with a plain `CREATE INDEX`, which blocks writes to
`journal_line` (every posting) while it builds. On a large journal, run the migration in a maintenance window, or
create the index `CONCURRENTLY` by hand first (the migration's `IF NOT EXISTS` then skips it). The command filter needs
no migration.
