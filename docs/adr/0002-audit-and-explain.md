# ADR 0002: Audit trail, provenance and explain

Status: accepted (issue #33). Date: 2026-11-05.

The design doc fixes what the audit trail holds (command, actor, on-behalf-of user, policy decision,
approver, time, reason and evidence) and what explain does (walk back from a number to entries,
commands, source documents, actors and evidence). These are the choices made in code.

1. **One audit record per committed step, written in the commit transaction.** `AuditTrail.Build`
   (in `NewDay.Kernel`) turns a committed plan's steps into `AuditRecord`s; it is pure, the commit
   time is passed in. A kernel store writes them in the same transaction as the events and journal
   entries (the PostgreSQL kernel into an append-only table), not through an after-commit sink, so a
   committed command can never lack its audit record and explain never meets an entry without one.
   Sync-reactor follow-ups get their own record (same plan id and time, next step number).
   Simulations, refusals and duplicate retries write nothing. A command id has at most one audit
   record per tenant (enforce with a unique index). The command payload is stored as JSON next to
   its contract name; a store reads it back with `ModuleCatalog.CommandType(name)` (KernelJson cannot
   read a value declared as the abstract `Command`).
2. **Who and why travel in `CommandContext`, from the session.** `OnBehalfOf` (the person an agent
   acts for) and `Provenance` (reason and `SourceReference`s to the inputs: email, file with content
   hash, e-invoice, event) are set by the host from the authenticated session and the agent runtime,
   never by the command payload. They are not part of the idempotency fingerprint. The plan runner
   strips `Provenance` from the context handlers see, so document-derived text cannot reach a
   decision (design rule 7); handlers still see the actor.
3. **Reads are stored in a plain form.** `AuditRead` keeps the kind (version, value, number), the
   stream and the version read, or the value used as canonical JSON. This is what lets explain show
   "rate 24% from the rate table" without re-running anything.
4. **A journal line can name its party.** `JournalLine.Party` (`PartyRef(kind, id)`, e.g.
   `customer:C`) is optional. The ledger needs it to total and explain a party's balance on an
   account (like a source type and number on a G/L entry); dimensions are company-configured and do
   not fit. Posting rules for receivables and payables lines set it.
5. **Explain is a read-side kernel service.** `IExplainService` and `IRecordHistory`
   (Abstractions) are implemented once by `ExplainService` (`NewDay.Kernel`) over
   `IKernelHistory`, which every kernel store implements (an aggregate and a keyset-paged page of
   entries by filter, audit records and events by command id, a stream's events). The aggregate lets
   a database answer the amount with `SUM`/`COUNT` instead of loading a whole account. REST, the MCP
   `explain` tool and the UI call the same service. Targets: a balance (account and/or party,
   optional posting-date range), an entry, a single line, a document number. The amount and count
   cover every matching entry; detail is paged in journal order (`MaxEntries` at most 1000, `After`
   the last sequence seen, `Truncated` when more follow). Only primary-ledger lines count, so a
   parallel ledger never doubles a balance.
6. **Modules explain their own lines through a hook.** `IModuleBuilder.Explain(ILineExplainer)`
   registers a pure explainer that gets the posted entry, the posting command's audit record and its
   events, and returns `ExplainFact`s (code, label, value, source stream). The tax engine uses it to
   show the category, the dated rate and the base of a tax line; the kernel knows nothing about tax.
7. **Record history comes from the event stream.** A master-data record is a stream, and its
   versions are stream versions. `GetHistoryAsync` folds the stream's events with the record's
   projection and groups consecutive events of one command into a change with actor, on-behalf-of,
   time, command name, before and after state and the changed fields (camelCase JSON paths). No
   separate change-log table. *Amended by ADR 0006:* master data and settings are versioned records
   with a change log (`record_version`), as the design doc says; their history comes from that log.
   This point still holds for event-sourced streams.
8. **Scope.** Journal entries are per company: explain only sees the caller's company. Streams and
   their history are per tenant (each tenant has its own database).
9. **Free text from outside is opt-in in explain and history.** A command's reason and the labels
   of its sources may carry text an attacker controls (a file name, words an agent copied from an
   email). Explain and history leave them out unless the request sets `IncludeFreeText`; kinds, ids
   and content hashes are always returned. The UI sets it for people; the MCP tool should not, so an
   agent does not read document text on its way to choosing the next command (design rule 7). Whether
   agents may ever see it is open for Villem (issue #33). Source ids should be kernel- or
   host-generated (blob keys, event ids, document numbers), not a sender's message id. Entry and line
   descriptions are written by handlers and treated as trusted; a handler must not copy document text
   into them. *Clarified by ADR 0009 item 4:* line texts may use master and setup data (a customer's
   name, a posting group's description), which agents can already read through records and lookups;
   never a document's or a line's own text.
   Known limits, accepted while parallel ledgers are reserved and the store is in memory: totals and
   a page are separate reads (totals can move between pages while entries post), and an entry with
   lines only on a parallel ledger is not found by an entry, line or document target.
10. **Policy decisions are a placeholder.** `AuditRecord.PolicyDecisions` exists and is always empty
   until the policy engine lands; its shape may grow then.
