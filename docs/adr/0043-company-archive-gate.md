# ADR 0043: An archived company is a kernel record with a gate; the system actor is not gated

Status: accepted (issue #699). Date: 2026-12-10. Spec: [company-archive](../specs/company-archive.md) (waits for
Villem's approval).

**Context.** A tenant needs to put a company away (a trial copy, a company that stopped trading) so that nothing
changes in it and it leaves the company lists, without deleting anything: corrections are by reversal and the books
must stay readable. The kernel already refuses commands of a feature that is off with a gate in the plan runner
(feature flags), so the shape exists.

**Decision.**

1. **A kernel record with a gate.** `company-archive/{company}` holds `CompanyArchiveState(Archived)`, changed only by
   `company.archive` and `company.unarchive` (a reason each; only a person unarchives; `record.restore-version` is
   refused on the category). `PlanRunner.RunStep` refuses every step in an archived company with `company.archived`
   after the feature gate and before any hook. The record is a value read (`IReadContext.Use`), so it is in the read set
   and the audit of every company command and an archive between the phases reruns the decision. Reads are not gated.
2. **Exemptions by attribute, kernel commands only.** `[AllowedInArchivedCompany]` marks the two archive commands and
   the two personal-data commands a person sends; the catalog refuses the attribute on a module's command.
   One exemption is by content, in the gate itself (#885): the answer to an approval that waits for exactly
   `company.unarchive`, since a company whose policy holds that command could otherwise never be unarchived. The hooks
   that modules register on `approval.approve` and `approval.reject` run for such an answer too, so a hook on these two
   must not take it for granted that the company is not archived.
3. **The system actor is not gated.** Workers that follow events finish what was committed before the archive (a
   refused follow-up is never retried after an unarchive). Work the system starts on its own leaves archived companies
   out itself: the scheduler, the country pack update run, the e-invoice poll and status refresh, the mailbox poll and
   address pass, the inventory cycle and production period-end passes and the development seed. The scheduler's own
   `schedule.record-run` reads the archive record and saves nothing in an archived company, so no run is written there
   whatever the timing between a tick and an archive.
4. **Tenant-level commands run without a company and are not gated.** Over REST and MCP a plan made only of tenant-level
   commands now runs with no company, whatever company the caller names, as the host's command routes already ran them
   (identity ADR 0003). Such a command is no longer in the named company's activity log, and that company's policy
   rules do not apply to it; provenance sources are still checked in the company the caller names. `person-data.*` and
   a plan that mixes in a company-scoped command keep the company; `company.create` runs in its new company.
5. **The classification is held by a test.** `CompanyArchiveArchitectureTests` lists every system actor id and hosted
   service under `src/` with what its work is (follows events, starts on its own, runs in every company, reads only,
   no company); a new one fails the test until it is classified.

**Consequences.** One check in the runner covers REST, MCP, schedules, approvals, plugins and in-process callers alike.
The price is decision 3: a new pass the system starts on its own must leave archived companies out by itself, and the
architecture test is the reminder. `GET /companies` and `list_companies` leave archived companies out unless asked
(`includeArchived`), and every row says `archived`.
