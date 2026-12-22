# ADR 0063: Commands only a person signed in now may run

Status: accepted with the orchestrator's decisions on #813 (spec review, logged on #194). Date: 2026-12-22. It builds on
step-up (`[RequiresRecentSignIn]`, bank spec B98 and decision 22) and on the policy on sync-reactor follow-ups (#562).

**Context.** Filing a VAT return, recording an annual report filing and reopening or hard-closing a fiscal year were
"person only" by a check in each handler: the actor kind is `Person`. A schedule saved by a person runs as that person
(its `RunAs`), so a schedule could file a return with nobody signed in; a sync reactor's follow-up inside a person's
plan, or an approval, ran in a person's context too. Each module checked on its own, so the next person-only command
could forget a route.

**Decision.**
- *One declaration on the command.* `[RequiresSignedInPerson(Code, Rule)]` (`NewDay.Kernel.Abstractions`, beside
  `[RequiresRecentSignIn]`): the command keeps its existing error code and rule, so clients see the same refusal as
  before; `Field` names a field when the old refusal did (the year-end commands name `start`). Without arguments the
  default is `kernel.signed-in-person-required`, rule `signed-in-person`. The refusal carries no arguments and no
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
  binding filings and irreversible year actions, which a company can tighten through policy but never loosen.
- *Declared now:* `vat.file-return`, `vat.amend-return`, `vat.set-first-period`, `annual-report.record-filing`,
  `year-end.reopen`, `year-end.hard-close`. Not declared: `journal.*` (scheduled recurring journals keep working) and
  `year-end.close`. The other person checks in modules stay as they are until each is decided (follow-up issue).

**Consequences.** One rule for every route (schedule, follow-up, plugin, agent, approval), enforced where no module can
forget it, and visible in the contracts. A person whose token has no `auth_time` (a production Entra app registration
without the optional claim `auth_time`, which the identity spec requires) can no longer run these six commands: the
rule fails closed, as step-up does. The host logs warning 4622 once per process and issuer when an Entra ID token has no
`auth_time`, naming the issuer only; `infra/live/entra.sh` gives the live registration the claim, and it must run before
a server with this decision is deployed. Partner manifests cannot declare the attribute yet (out of scope). A person's own
token used by automation over MCP still counts as a person signed in; refusing declared commands on the MCP surface is
a separate decision.
