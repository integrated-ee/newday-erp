# ADR 0028: The provenance envelope, the reason rules and the activity log's reads

Status: accepted for #368 (spec `docs/specs/provenance-and-activity-log.md`). Date: 2026-12-02.
Decided by the implementer under the delegation of 5 Nov, within the orchestrator's decisions on the spec's open
questions; Villem reviews afterwards.

**Context.** The spec fixes what callers see (the `provenance` body member, `kernel.reason-required`, the
`activity.list` query and its view). Some choices of how the kernel and the surfaces do it are not in the spec or the
design doc; they are recorded here.

**Decision.**

1. **Where the reason rules run.** `PlanRunner.Run` takes the execution mode. The agent rule is checked on the context
   before the policy and before any hook: an execution is refused on its first step (nothing read, drawn or stored for
   approval); a simulation runs as with a reason and gets the warning on its first step. The rule of commands marked
   `[RequiresReason]` is checked per step, before the step's hooks, for persons and services only (agents are covered by
   the agent rule, so one missing reason gives one message); not for sync reactor follow-ups and not for the commands an
   approval runs (their request was checked when it was made). This is the one place simulate and execute differ
   (logged exception to design rule 3).
2. **A command's reason member** (`[RequiresReason(Member = ...)]`) must name a public `string` property; the catalog
   refuses anything else. The audit trail records its trimmed text as the reason when the context gave none.
3. **The envelope's schema** is built once in `ProvenanceEnvelope.Schema(kinds)` (the source kinds are the record
   entities and the kinds modules declare with `IModuleBuilder.SourceKind`, minus the kinds only the kernel vouches
   for: `event`, `email`, `schedule`, `exchange-rates`). OpenAPI references it as `components.schemas.Provenance` from
   every command schema and `PlanRequest`; the MCP tools inline it, keeping `maxItems` (which the provider-safe
   reduction would otherwise drop). The command schema in the UI metadata does not carry it, so forms never render it.
   The Banking module declares `bank-entry`, the Documents module `file` (`sha256:{hex}` of a stored file, checked
   in the host's blob store through `ReadScope.Services`).
4. **Where the log lives.** `activity.list` is a kernel query (`ModuleCatalog.KernelQueries`), served and described in
   every catalog without being one of the modules' `Queries`; its grid view ships with `ActivityLogModule`, which the
   distribution installs. A catalog built for one module's tests keeps exactly that module's reads and views.
5. **The activity log's index rule.** `ActivityLog.Split` reads a query through the index of its first set filter in
   the order record, actor, on-behalf-of, command, commit time; every other filter is checked on each audit record
   examined, at most `ActivityQuery.ScanBudget` (5 000) per page, then the page ends with the cursor of the last record
   examined. Both kernels page through `ActivityLog.Page`, so their pages and cursors are the same. A commit-time range
   is read newest first by `(committed_at, id)` through its index, so it is O(page) however old the range is. The cursor binds
   the company, a fingerprint of the filters and the last command id. PostgreSQL schema version 7 adds the indexes
   `audit_record (company, id)`, `(company, actor->>'id', id)`, `(company, on_behalf_of->>'id', id)`,
   `(company, command_name, id)` and `(company, committed_at, id)`; the record filter goes through the existing
   `event` and `record_version` keys. "Newest first" is audit record id descending, the commit order of the in-memory
   kernel.
6. **Sealing.** The reason and each source label are sealed in the `audit_record.provenance` column for each subject the
   step reads (`person-data.subject/...`) and seals data of, with the key kind of that data (document when it seals
   document data, else master), nested in subject order (kind, then id, ordinal). No key is created or fetched for a
   reason alone, with one exception: a subject a journal line names as its party is sealed with its document key even
   when the step seals no text of it (a posting is document data with retention; the privacy-protective choice). The
   in-memory kernel keeps the same seal set per audit record, so both kernels hide the same reasons. A layer no
   candidate opens reads as the placeholder, never as ciphertext; only a key that opens a layer counts. On read the subjects of the record's own read set are tried in reverse order, skipping one a layer was
   not sealed for, so nothing more is stored. The in-memory kernel keeps the texts and hides them on read like any
   personal text. `hasReason` reads whether a reason is stored, so it stays true after an erasure.
   *Amended by [docs/specs/provenance-shared-key.md](../specs/provenance-shared-key.md) (#811):* "nested in subject
   order" becomes one shared key. A text of one person stays `pd1:`; a text of two or more is sealed once as `pd2:` with
   a random key split into one share per person in the same order (the nesting grew the text by about a third per
   person). Old nested texts stay readable: they are opened from the last person backwards, each person opening at most
   one layer. Shares are matched to the read set's subjects in order, each tried about once; the first share nobody
   opens reads as the placeholder. A reason or label that already has a sealed form is stored as the placeholder and
   never sealed or opened again.
7. **Read scope.** `ReadScope` gains `Reader` (the caller's actor: free text from outside reaches a person only),
   `TimeZone` (the company's zone for the date range and the shown times) and `Services` (for module checks that need
   a platform store).
8. **Grid hints.** Read-model rows may declare `[ActorKindField]` (a principal column with its kind column: name, agent
   tag and the row's `data-actor-kind`), `[RecordLink]` (`{entity}/{id}` as a link) and `[CommandOptions]` (the
   installed commands with their labels as options, leaving out internal and preview-feature commands); a text column
   with `[ExplainDocument]` is a button that explains the document.

9. **Claimed sources never loosen policy** (review M1, PV90-PV92). Policy conditions see the kinds of a vouched provenance
   (the kernel's and its trusted workers') as `sources`, and the kinds of any other provenance (a caller's envelope, the
   scheduler's) as `claimedSources`. The kernel's trusted workers (inbox hand-on and mail, e-invoice workers, document
   rendering and email) vouch for the provenance they build; the scheduler's and the surfaces' never are. Claims only
   tighten: a command with claimed sources is matched twice, with them and with none, and the stricter level holds, so
   no expression (a negation, a fallback to a less specific rule) loosens a decision. `policy.update` still refuses a
   condition on `claimedSources` at an auto-run level as a hint (`policy.condition-not-allowed`, rule
   `claimed-sources-tighten-only`). A consequence class is lowered only by a
   vouched provenance, and names the decision whenever no rule is stricter, also when a rule requires approval as well.
10. **Approval requests seal their provenance** (review M2, PV93). `approval.request`, `approval.requested` and the
    approval's state carry the plan's provenance with `provenanceSealedFor`: the subjects the proposal names and seals
    data of, with that data's key kind. They implement `IProvenanceCarrier`, so the personal-data inventory seals, opens,
    hides and lists the reason and labels like any personal text; the approved commands are audited with the stored
    provenance (PV94). *Amended by [docs/specs/provenance-shared-key.md](../specs/provenance-shared-key.md) (#811):* a
    text of two or more people is sealed once with a key they share (`pd2:`, random shares drawn in the commit), so the
    fingerprints of the `approval.request` command in `plan_log` and `command_log` are computed with the provenance
    texts masked (`*`); the proposed commands' personal members are sealed for the fingerprint as before.
11. **Schedules keep their reason** (review M3, PV95). `schedule.create` and `schedule.update` take an optional `reason`;
    the kernel keeps the request's provenance reason there when it is left out. Saving, by a person or a service, a
    schedule whose steps include a marked command needs a reason (field `provenance.reason`). The schedule's `reason`
    follows the rules of `provenance.reason` (`provenance.invalid-reason`, field `reason`, `maxLength` 1000). A schedule saved by a plan
    an approval runs keeps the approval's stored reason. Each occurrence runs with that reason
    plus the occurrence; a schedule saved without one runs a marked step with no reason, so the step is refused until it
    is saved again with one.
12. **Uploads** (bank statements, the inbox) take the reason from the multipart field `reason` (the envelope's reason
    rules); an agent's upload without one is refused before anything is stored (400 `kernel.reason-required`, field
    `reason`, PV97).
13. **Reasons say something** (PV98): white space and invisible characters alone are no reason; control characters
    but line breaks and tabs and text direction controls are refused; on the wire a reason also needs a letter or digit,
    and the kernel counts a reason without one as none. Sources are refused when the
    request works in no one company of the caller (a tenant-level call, a plan that creates a company) or nothing can
    check them (fail closed); a record read that fails while checking a source makes it unknown, never a server error.
14. **Keyset caveat.** "Newest first" is audit record id order (commit time order for a commit-time range). An id is
    drawn when the record is inserted, not when its transaction commits, so a commit that is slower than a later one
    can land behind a page already read, as for journal entries (`FindEntriesAsync`).

**Consequences.** Every surface gets the reason rules from the kernel, including in-process callers that build an
agent context. In-process code that runs marked commands as a person (the dev seed's admin plans) gives a reason.
