# ADR 0025: General journal in the web — list index, record, source links, Debit and Credit cells

Status: accepted for #363 (spec `docs/specs/general-journal-ui.md`). Date: 2026-12-02. Decisions made in code that the
design doc and the spec leave to the implementer; the spec's open questions 1–8 are followed as the orchestrator decided
them (logged on #194).

1. **The list reads a list index** (ADR 0015). `ledger.journal-list` over the `ledger.journal` projection
   (`JournalState`), laid out by `ListKeys.DocumentEntries`: the company partition and a `status` partition at
   `{posting date}{sep}{number}`, and a `number` sort partition. `journal.list` reads it with
   `ListIndexReads.DocumentScan`, like the sales and purchase document lists, so a page without a search or a second
   condition reads O(page) (GJU9), simulate writes no entry (GJU11), and both kernels give the same pages (GJU13). A
   `journal.reverse` changes the journal's state and so moves it to the `reversed` partition in the same commit (GJU5).

2. **The record's account names come from explain.** `general-journal` reads the journal's first entry (its posting)
   through `IExplainService.ExplainAsync` with a document target and one entry, and takes each line's
   `AccountName` (ADR 0013, the name at posting). The record and its entries section therefore never disagree (open
   question 7). Debit, credit, description and dimensions come from `JournalPosted` as given.

3. **The source of an account's journal line is resolved in the kernel's explain service.**
   `AccountLine.Source` (`RecordLink(Entity, Id)`) is the record of an event of the posting command whose stream
   category is a registered record type's (`ModuleCatalog.RecordReads`): the one keyed by the entry's own document
   number when the command appended one there (a settlement's unapply posts under one document and appends to
   others), else the first in log order. The id is the stream key without the `{company}:` prefix, unescaped once, so
   it is the document number even when a series prefix has a '/' or a space (ADR 0008 item 5).
   `ExplainService.AccountLinesAsync` asks `IKernelHistory.FindRecordStreamsAsync` once per page: streams only, never
   event payloads, one row per entry (PostgreSQL: two `LATERAL … LIMIT 1` reads per entry, the preferred key through
   the `(category, key, version)` index and the first event through `event_command_position`, an index-only scan of `event (command_id, position)` that stops at
   the first match (#378, docs/specs/kernel-event-command-index.md; before: `event_command` plus a sort); the interface default
   and the in-memory kernel choose over the commands' events), so a page stays O(page) even when a command has
   thousands of events. The commands' full events are read only for lines with a party, as before (ADR 0024). No
   schema change and no new projection. The `IExplainService.AccountLinesAsync` default leaves `Source` null. A
   revaluation (no record type yet) has none (GJU51).

4. **A generic column link hint.** `[Link(entityField, idField)]` on a read row member generates
   `hints.link = { entityField, idField }` in the UI metadata; the generator refuses a link naming a field the row does
   not have. `account.journal-line-list` gains hidden `sourceEntity` and `sourceId` and links `documentNo`. The web
   app renders such a cell (and a `reference` cell of a record's lines, e.g. a journal line's account) as a link to the
   record when the app has that record type, otherwise as text; a click opens it in the app and never also activates
   the row (which explains the line).

5. **`$self` into a plain text field.** When the record shows nothing but its id (`journal.reverse`'s `journalNo`
   GJ-1), the field gets the id as text (GJU27); otherwise it keeps `{ id, label }`, so a locked field shows the
   record's title (an inbox item), and `buildPayload` sends the id of exactly such an `{ id, label }` value (any other object goes out as it is). The record route unescapes its id once
   (`general-journal` as the sales documents), so a number with '/' opens however the route segment arrives, and
   `GET /records/{entity}/{id}` answers the id its stream names (`RecordLink.Of`) when the requested id is that id
   escaped, so `$self` hands `journal.reverse` or a credit memo the document number, not `2026%2FGJ 1`.

6. **Debit and Credit are form state, the command keeps one signed amount.** With `debitCredit` on `lines[].amount`
   the line row keeps what was typed in the two cells under UI-only keys (`__debit`, `__credit`, never sent, like the
   row key) and the amount as debit − credit; a row with both has no amount, so it is neither simulated nor sent and
   Post stays disabled. Totals and the difference are computed with the exact decimal helpers (BigInt), never
   binary floating point. The server's error on `lines[i].amount` shows on the filled cell, Debit when both are
   empty. Post is disabled while the difference is not zero or a row has both (spec open question 4; elsewhere Post is
   never disabled by a client rule).
