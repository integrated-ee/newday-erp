# ADR 0062: A scheduled input may store content

Status: proposed with docs/specs/report-export-and-scheduling.md, section 5, "Preparation" (#96). Date: 2026-12-22.
It amends the contract of `IScheduledInput` (`src/NewDay.Kernel.Abstractions/Schedules.cs`), which says an input
"never writes".

**Context.** A report schedule's step is `reporting.send-report-pack`. Its files must exist before its plan commits:
the delivery event names them by hash, and the e-mails the same plan requests attach them. Making them is I/O (report
reads, spreadsheet writing), so no handler can do it. The scheduler gives a command one place for I/O before it runs,
the command's `IScheduledInput`, and that place may not write. An occurrence can also be tried more than once (a
transient failure, a crash, a timeout), and every try must send what the first try made. Otherwise a late e-mail
would hold other numbers than the delivery's record says.

**Decision.**
- *What an input may write.* An `IScheduledInput` may store content in the content store by hash (`PutAsync`) and pin
  it write-once (`PinAsync`). It never writes kernel state: no events, no rows, no other module's records. The doc
  comment of `IScheduledInput` says so.
- *Only events reference it.* Stored content is referenced only by the events of the plan that the input's command
  produces. Content of a try whose plan was refused, failed or never ran stays in the store, referenced by nothing.
- *Retries repeat the first try.* An input that stores content pins a manifest of it, after the content, under a name
  derived from the command's id (on a schedule, the step id of the occurrence) and its request. A try that finds the
  pin uses the pinned content whole and does no other I/O. When two tries race, `PinAsync` returns the winner's.
- *Its own area.* Report deliveries store their files and manifests in the content store's area
  `report-deliveries`, so deleting them when their retention ends never touches content that another module stored
  with the same bytes (an inbox attachment of a forwarded report, for example).
- *Simulation stores nothing.* A simulated preparation reads a manifest that is already pinned, and stores and pins
  nothing.
- *A slow input is transient.* An input that runs past its time budget throws `TransientResultException`. The
  scheduler records nothing and the occurrence stays due, as after any exception from an input.

**Alternatives rejected.**
- *The file bytes in the event.* Every delivery would add megabytes to the event store, every replay and every reader
  of the stream would carry them, and the bytes would still need a second copy to attach to the e-mails.
- *A command that stores the files, and then the send.* Two plans per occurrence. The first could commit files that the
  second never sends, and one delivery would need a chain of steps where the scheduler has one step and one plan.
- *Making the files in the e-mail worker after the commit.* The delivery would commit before its files exist. A report
  that cannot run would fail after the event that says the pack was made, and a retried worker could read other
  numbers than the first one.

**Consequences.** The doc comment on `IScheduledInput` changes in increment S3a. The content store gains areas
(increment S1) and `UnpinAsync` and `DeleteAsync` (increment S9). Leftover content of refused or failed tries is not
swept: the delivery retention deletes only what expired deliveries name. Another input may store content the same
way, with a manifest pin for its retries.
