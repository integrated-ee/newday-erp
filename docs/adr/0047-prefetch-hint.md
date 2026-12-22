# ADR 0047: A prefetch hint on the read context

Status: accepted by the orchestrator under Villem's delegation (issue #786). Date: 2026-12-22. It builds on the
two-phase commit of the kernel (docs/system/components/Kernel.md) and on the batched row loads of PR #810.
(0046 is left for the decision of issue #809.)

**Context.** A handler reads its state one stream at a time (`IReadContext.Get`), and in the PostgreSQL kernel each
first read of a stream is a round trip: about 0.5 ms on a local database, of which 0.013 ms is spent in the server. Over
a 24-month demo company these reads were most of the run (issue #786). A handler usually knows several of the streams it
is about to read before it reads the first, but had no way to say so. Rule providers already could
(`IRulePrefetch`), and the plan overlay loads the rows it folds together through the internal `IPrefetchingView`.

**Decision.** `IReadContext` gets one method and one constant:

```csharp
void Prefetch(IReadOnlyCollection<StreamId> streams) { }   // default: does nothing
const int MaxPrefetch = 1000;
```

- *It is a hint about speed, never about results.* A call records nothing in the read set, adds nothing to the plan's
  footprint, takes no lock and cannot cause a conflict. For the same state and command, a handler with the call and one
  without it give the same decision, events, read set (same reads in the same order), footprint count, conflicts and
  simulate result. Only a following `Get`, `Use`, `GetWithVersion` (or another recording read) records, as it did before.
- *What a stream named and never read does.* Nothing. Its row is fetched and kept as the stored JSON; it is deserialized
  only by the read that needs it. So a row that cannot be deserialized, a category without a registered projection, and a
  sealed state whose personal data key is missing or erased do not fail, and do not ask the keyring for a key, unless the
  stream is read. If it is read, it answers or fails exactly as an unhinted read.
- *Input.* `null` is an `ArgumentNullException` in the kernels' context (`RecordingReadContext`), in memory and in
  PostgreSQL alike; the interface's default body ignores every argument, so a context that does not override it accepts
  `null`. Callers pass a list. An empty list, duplicates, `default(StreamId)` entries, streams already read, streams changed by an
  earlier step of the same plan and streams that do not exist are all allowed. A stream that does not exist is remembered
  as empty, so reading it later costs no round trip either; the read still records its absence.
- *Bound.* One call loads at most the first `MaxPrefetch` (1000) distinct streams of the list, in list order.
  `default(StreamId)` entries and repeats are dropped before counting, so they use up none of the 1000; streams already
  read, changed by an earlier step or not existing do count, since they are left out only afterwards. The rest are
  read one by one, as without the hint: a longer list is not an error. A caller with more to read calls once per page,
  just before it reads the page.
- *When it queries.* The PostgreSQL view leaves out what it holds already and then loads the rest in one statement. With
  fewer than two streams left it does nothing, since one stream is one round trip either way. Derived subject ledgers
  (`PersonalDataLedgers`) are left out; they are not stored rows.
- *Which snapshot.* The rows come from the same transaction snapshot as every other read of the plan's phase 1, so a
  prefetch cannot mix two states of the database. In phase 2 (commit under locks) the read set is loaded together as
  before; if the command is decided again there, the hint works on that transaction's view in the same way.
- *Earlier steps of the plan win.* The overlay passes on only the streams the plan has not changed, and `Load` looks at
  the plan's own changes first, so a later step still sees an earlier step's effects.
- *In memory it does nothing* (after the null check). The interface's default implementation is an empty body, so other
  implementations of `IReadContext` (test doubles, the read-side rule view) need no change.
- *Plugins.* WebAssembly plugins get no host function for it in this version: their hooks are called with the state they
  declare, and the contract of the plugin host is unchanged. Trusted modules' hooks (validators, contributors, providers,
  defaulters) receive the same `IReadContext` and may call it.

**How to use it.** Name streams that will nearly always be read, right before reading them; a stream read in one call of
twenty costs more bytes than it saves. Build stream ids only from input that has been checked, or guard them as the reads
do, since `StreamId` refuses malformed parts. Do not reorder reads for the sake of a hint: the order of the read set is
stored with the command.

**Alternatives rejected.**
- *A batch read, `GetMany`.* It returns states and so must record; every caller would have to choose between recording
  what it did not use and a second kind of read, and existing handlers would have to be rewritten around it.
- *Prefetch declared per command type* (as `IRulePrefetch` is for rule providers). Most useful sets depend on state read
  first (the lines of an order), which a declaration cannot see.
- *Learning from the previous run of the same command.* Fast, but what is loaded would depend on history, and a wrong
  guess is invisible in the code.
- *Asynchronous handlers with parallel reads.* Handlers are pure and synchronous by design (design rule 2), and one
  connection runs one statement at a time.
- *Refusing lists over the bound.* A hint must not be able to fail a command that would otherwise commit.

**Consequences.** The API is additive. A wrong or missing hint can make a command slower, never different, so tests of
behaviour need not change when hints are added. Tests of the hint itself compare a handler with and without it: same
outcome, read set and footprint, fewer statements. Users are listed in the system documentation of each module.
