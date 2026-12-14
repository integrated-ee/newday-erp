# ADR 0044: The kind of a journal entry

Status: proposed with docs/specs/slice-2/payments.md, section 6, "The entry says what kind it is" (#277). Date:
2026-12-14. It builds on ADR 0040, which added the first mark on an entry (`Closing`).

**Context.** A command can post several entries with the same document number. A payment command can post the
payment's entry, a settlement's realised exchange difference and a settlement's write-off. A line explainer sees one
entry and the command's events. It has to work out which entry it is looking at, and today it does that from the
lines. Different entries can have identical lines. For example, when the bank account is also the gain, loss or
write-off account, a settlement's two lines look like a payment's. Explain then gives one entry another entry's facts.
Issue #277 asked for an explicit marker on the posted event.

**Decision.**
- *The mark.* `JournalEntry.Kind` is an optional code that the posting module owns, for example `payments.payment`.
  It is the last optional constructor parameter, and `Reverse` keeps it. `JournalEntryBuilder.Kind(code)` sets it.
- *Meaning.* The kernel gives the kind no meaning. It stores the kind, returns it on reads, and carries it on
  `ExplainedEntry`, `JournalEntryOutcome` and `ExplainedEntryOutcome`.
- *Form.* Null means no kind. Any other value must match `^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$` and be at most 64
  characters. The constructor throws `ArgumentException` otherwise.
- *Storage (kernel migration 19).* The migration adds `journal_entry.kind text NULL`, with the `CHECK`
  `kind IS NULL OR (kind ~ '…' AND length(kind) <= 64)`, using the same pattern. There is no default and no backfill,
  so every existing row stays NULL. The table is append-only, and posted history is not rewritten.
- *Explain.* When an entry has a kind, the kind decides which facts the entry can get. Entries without a kind (older
  entries, and other modules' entries) keep the rules each explainer had before.

**Alternatives rejected.**
- *A member on the event, as the issue proposed.* An event cannot name an entry. Entries get their sequence only at
  commit, and the explainer does not see where an entry sits among the command's entries. The member would have to be
  a position that the kernel exposes first. A contributor's entry, or a handler that posts in another order, would
  then move it without anyone noticing.
- *The posting copied into the event.* This duplicates the ledger in the event store, and the explainer still has to
  match by content. Content is not unique: a payment of 100.00 and a write-off of 100.00 on the same two accounts have
  the same lines.
- *Expose the entry's position in its command (`journal_entry.entry_no`).* It needs no schema change. But the
  convention "the payment's entry is posted first" is implicit and fragile, and it marks nothing for readers outside
  explain.

**Consequences.** One nullable column. Simulate sees the kind, because it is on the entry while the entry is decided.
The generated contracts gain an optional `kind` on the two outcome records. No event schema changes. Other modules
can adopt kinds for their own explainers later. The servers must be migrated to schema 19 before the new binary
serves.

**Known limits.**
- The kernel does not check that a kind's first segment names the module that built the entry. A module can post
  entries inside another module's command, so the command does not tell who built it.
- The harm from a misused kind is bounded, because explainers also need the matching event in the same command.
- Revisit this when plugins post entries.
