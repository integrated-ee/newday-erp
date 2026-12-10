# ADR 0037: Contributors may write their own module's record versions

Status: accepted (implementer, #523; for the orchestrator's review). Date: 2026-12-04. Builds on ADR 0034
(manufacturing) and the hook model of the design doc ("Commands, not table writes": contributors add to a handler's
decision).

**Context.** Manufacturing M4 (docs/specs/manufacturing.md §14, MF140–MF146, erratum E65) appends a subcontract receipt,
its reversal and an invoice difference to a production order in the commit of Orders' and Purchasing's commands
(`purchase.post-receipt`, `purchase.reverse-receipt`, `purchase.post-invoice`, `purchase.post-credit-memo`,
`purchase.reverse-credit-memo`). The production cost stream reads production movement rows and the order's pending row,
which are records (`production-movement/…`, `production-pending/…`), not events. A contributor could add events and
journal entries but no record versions, so Manufacturing could not write them without a second command (which would
break MF140's single commit and simulate = commit).

**Decision.** `Contribution` gains `Records` (`IReadOnlyList<RecordWrite>`, default empty, `init`). The plan runner adds
a contribution's record versions to the decision after its events and entries (`Decision.AndSave`), so the kernel
checks them exactly as a handler's: the category must be a registered record category, a stream gets either events or
records, and simulate returns them as it returns a handler's. A contributed record in a kernel-owned category is refused
even on a kernel command (as contributed events are: only the handler's own may touch kernel streams). A contributor writes only its own module's records (a
review rule, as for events).

**Alternatives rejected.**
- *A synchronous reactor on Orders' events that sends a follow-up Manufacturing command* (e.g. "append subcontract
  receipt"). The follow-up commits separately, so the receipt could commit while the follow-up is refused (a closed
  order, a backdated row): GRNI would be credited with no WIP debit for a while, and simulating the receipt would not
  show the WIP line (MF140 needs both in one entry; design rule 3, simulate = commit). It would also need a public
  posting command on Manufacturing that anyone could send to put cost into an order's WIP without a document, which
  rule 1 (commands carry the business meaning) and the review of posting commands argue against.
- *Manufacturing's movement rows as events.* The cost stream and the worker read movement rows by version; turning them
  into events for this case only would split one model in two.

**Consequences.** Existing contributors are unchanged (the member defaults to empty). The audit and the commit footprint
include contributed records like a handler's. Other modules can now keep their own rows in step with another module's
command in the same commit without a reactor.
