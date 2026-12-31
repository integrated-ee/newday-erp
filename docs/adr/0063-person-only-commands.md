# ADR 0063: Commands only a person signed in now may run

Status: accepted with the orchestrator's decisions on #813 (spec review, logged on #194). Date: 2026-12-22. Extended the
same day from six commands to thirteen (#859: which ones by the decision lead, how by the orchestrator, both logged on
#194), and with a fourteenth by #1107 (`docs/specs/second-person-setting.md`). It builds on step-up (`[RequiresRecentSignIn]`, bank spec B98 and decision 22) and on the policy on sync-reactor
follow-ups (#562).

**Context.** Filing a VAT return, recording an annual report filing and reopening or hard-closing a fiscal year were
"person only" by a check in each handler: the actor kind is `Person`. A schedule saved by a person runs as that person
(its `RunAs`), so a schedule could file a return with nobody signed in; a sync reactor's follow-up inside a person's
plan, or an approval, ran in a person's context too. Each module checked on its own, so the next person-only command
could forget a route. The commands that make a payment file, confirm a mailed bank statement, guard a vendor's bank
account and unarchive a company had the same kind of check (#859).

**Decision.**
- *One declaration on the command.* `[RequiresSignedInPerson(Code, Rule)]` (`NewDay.Kernel.Abstractions`, beside
  `[RequiresRecentSignIn]`): the command keeps its existing error code and rule, so clients see the same refusal as
  before; `Field` names a field when the old refusal did (the year-end commands name `start`, `bank-import.confirm`
  `proposalId`, `vendor.set-callback-phone` `phone`). Without arguments the default is
  `kernel.signed-in-person-required`, rule `signed-in-person`. The refusal carries no arguments and no
  suggestion, so a code's texts must not name any. The catalog reads the declarations once
  (`ModuleCatalog.PersonOnly(Type)` and `PersonOnly(string contractName)`); a declared `[InternalCommand]`, or a code
  that is not an error code, is a catalog problem.
- *"A person signed in now".* `Actor.Kind == Person` and `SignedInAt` is known, however long ago (no window: that is
  step-up's job), and the step is not a follow-up. The kernel never sets `SignedInAt`; the host does from the token's
  `auth_time` (and the development caller from the request time, never outside Development and Testing). Since the
  development caller's sign-in is always now, its person also passes step-up (`[RequiresRecentSignIn]`) in Development
  and Testing.
- *Checked by the kernel, per step.* `PlanRunner.Decide` checks every step, in simulate and execute alike, after the
  step-up rule and before the reason checks and the step's hooks. A follow-up at any depth is refused
  `kernel.person-only-in-follow-up` (rule `person-only-not-follow-up`) and the whole plan with it; any other step that
  is not run by a person signed in now gets the command's own code. A retry of a committed command id returns its
  stored result, whoever retries.
- *Step-up answers first.* Where a declared command also needs a recent sign-in, a person with no known sign-in time is
  asked to sign in again (`kernel.recent-sign-in-required`) and a follow-up is refused `kernel.step-up-in-follow-up`, as
  before the declaration.
- *Nothing is looked up for the refusal.* It comes before the hooks and the handler, so it is the only error, and it
  does not say whether the vendor, payment file or pending import the caller named exists (#859).
- *Approvals.* `approval.requested` gains a trailing optional `requestedBySignedInPerson` (folded into
  `ApprovalState`). Asking is a decision of the plan first, so an agent's or an unsigned person's proposal is refused at
  ask time and no approval is stored. Approving runs a declared command only when the request was made by a person
  signed in (the flag is `true`) and the approver is a person signed in now; an approval stored before the flag
  (`null`) never runs one and stays pending. Such an approval is fixed by rejecting it and asking again: a person
  signed in asks, so the new request carries the flag.
- *Schedules.* Nobody is signed in when a schedule runs: `schedule.create`, `schedule.update` and `schedule.resume`
  refuse a declared step `schedule.command-not-schedulable` (field `steps[i].command`, rule `signed-in-person`); a
  schedule saved before the declaration is refused when it runs, before its principal is authorised (so no approval is
  asked), and recorded Refused. The runner clears `SignedInAt` in its run context.
- *Contracts.* Generated from the attribute: `personOnly: true` in the UI metadata, `x-person-only: true` on the
  command's REST operations (execute and simulate), and one generated sentence in the MCP tool's and the OpenAPI
  operation's description.
- *Not a replaceable rule.* This is not a decision-rule slot of ADR 0041: it is an access invariant for legally
  binding filings, irreversible year actions, money leaving the company, the bank details it goes to, mailed bank
  statements and reopening an archived company, which a company can tighten through policy but never loosen.
- *Declared, fourteen commands.* Since #813: `vat.file-return`, `vat.amend-return`, `vat.set-first-period`,
  `annual-report.record-filing`, `year-end.reopen`, `year-end.hard-close`. Since #859, because they move money, guard
  bank details or reopen a company: `payment-file.create`, `payment-file.regenerate`, `bank-import.confirm`,
  `vendor.confirm-bank-account-change`, `vendor.record-bank-account-callback`, `vendor.set-callback-phone`,
  `company.unarchive`. Since #1107: `policy.set-second-person`, because it decides whether a company needs a second person
  at all; it also needs a recent sign-in and a reason. The handlers' own actor checks are gone for the first thirteen; every other rule (four-eyes, the
  callback, versions) stays in its module.
- *Not declared.* `journal.*` (since #1105 an agent's `journal.post` and `journal.reverse` wait for a person's approval,
  `docs/specs/agent-journals.md`; scheduled recurring journals keep working) and `year-end.close`, decided on #813.
  Decided on #859, these keep the check they have, in their module or in the kernel: `vendor.update`,
  `vendor.accept-vat-treatment`, `vendor.restore-version`, `customer.update`, `customer.accept-vat-treatment`,
  `customer.restore-version`, `number-series.define`, `stock.post-count`, `follow-up.set-settings`,
  `bank-account.create`, `bank-account.update`, `email.send`, `e-invoice.accept-duplicate`, `e-invoice.assign-vendor`,
  `planning.accept-proposals`, `project-entry.approve`, `project.set-billing-settings`,
  `project.set-invoice-line-person`, `company.set-details`, `company.restore-details-version`,
  `countrypack.acknowledge-update`, `feature.enable`, `feature.disable`, `release-ring.set`, `policy.update`,
  `approval.approve`, `approval.reject`, `notice.dismiss`, `rule-binding.set`, `schema.*`, `person-data.erase`,
  `person-data.export`, `extensions.*`. A declaration covers the whole command, so it cannot say a check of some
  values only (unblocking in `vendor.update` and `customer.update`, a family member in `number-series.define`) or one
  that lets an agent act for a person (`stock.post-count`). `PersonOnlyCommandTests` (Architecture.Tests) pins both
  lists.

**Consequences.** One rule for every route (schedule, follow-up, plugin, agent, approval), enforced where no module can
forget it, and visible in the contracts. A person whose token has no `auth_time` (a production Entra app registration
without the optional claim `auth_time`, which the identity spec requires) can no longer run these fourteen commands:
the rule fails closed, as step-up does. The host logs warning 4622 once per process and issuer when an Entra ID token
has no `auth_time`, naming the issuer only; `infra/live/entra.sh` gives the live registration the claim, and it must run
before a server with this decision is deployed. An approval stored by a server without #860 never runs one of these
commands, whoever asked for it. Live runs a version from before #860, so every approval of the thirteen commands that is
pending at that release must be rejected and asked again. Partner manifests cannot declare the attribute yet (out of
scope). A person's own token used by automation over MCP still counts as a person signed in, for these commands too
(decided on #859: what the UI can do, REST and MCP can do).
