# New Day ERP — rules for every agent session

New Day ERP is an agent-first ERP: AI agents do the routine work, people supervise. The team is
**Villem (product owner, reviewer) plus Claude Code agents**. Villem cannot read every line we
write, so **correctness is carried by tests, not by code review alone**. Every rule below follows
from that.

**Source of truth:** the design doc *New Day ERP — Architecture* (`docs/design/README.md` lists its
five parts, one file each). Read the relevant section before changing anything. If code and doc
disagree, stop and ask; never silently follow one.

## Non-negotiable design rules

1. **Commands, not table writes.** Every state change is a typed command. Nothing outside the
   kernel writes rows — not handlers, not plugins, not the UI, not migrations of business data.
2. **Deterministic core.** Handlers, validators, contributors, providers and defaulters are pure:
   state in, events or a typed error out. No I/O, no clock, no randomness, no LLM in posting,
   costing, numbering or period close.
3. **Everything can be simulated.** Simulate and commit run the same code path. A feature that
   cannot be simulated is not done.
4. **Corrections by reversal.** Posted entries are immutable. Every posting and settlement command
   has a compensating command. Master data and settings keep a version history.
5. **One contract.** REST, MCP tools, UI metadata and JSON Schemas are generated from the C#
   command and event records. Never hand-write a second definition of a contract.
6. **Same contract, different trust level.** Our modules run in-process as trusted .NET code;
   partner code runs as WebAssembly through Extism with WASI off, a fresh instance per command
   and fuel limits (release 1: Rust-class plugins only). Both use exactly the same hooks.
7. **Untrusted input stays out of decisions.** Text from emails, PDFs and e-invoices goes through
   a structured extraction step that returns fields only. Document text never reaches the step
   that chooses commands.
8. **Country-neutral core.** The core knows no country. Tax, e-invoicing, tax returns, payment
   references, registry lookups, bank connections, charts of accounts and holidays are extension
   points; each country ships as a localization module (`Localization.EE`, `Localization.EU`, ...)
   with its own version. Core code never mentions a country code, authority or format (EE, EMTA,
   RIK, KMD, e-arve); an architecture test enforces it. English is the base language.

## How every increment is built

The full process, roles and gates are in `docs/process.md`. In short:

1. **Spec.** The behaviour is described in the issue and the epic's approved spec
   (`docs/specs/<epic>.md`, merged with `villem-approved`), including the scenarios (given these events, when this command, then these
   events or this error). Villem approves specs per epic, in batches.
2. **Tests first, by a separate agent.** The `test-author` agent gets the spec and the public
   signatures only — never the implementation — and writes the scenario, property and unit tests.
3. **Implementation** until all tests pass. Do not edit the tests to make them pass; if a test is
   wrong, say so and get the spec clarified.
4. **Independent review.** Dispatch the `code-reviewer` subagent on the spec before tests and once
   on the PR's diff. Fix what it finds or explain why not; small fixes need no new round.
5. **Merge on green.** CI must pass (`tools/merge-when-green.sh`). During development CI runs
   locally, not on GitHub Actions (Villem, 2 Dec 2026). The PR gate is fast CI (Villem, 3 Dec 2026,
   #422): `tools/local-ci.sh --fast <commit>` builds everything and runs the touched projects' own tests
   on a clean worktree, and records a `local-ci-fast` status. Full CI (`tools/main-ci.sh`, status
   `local-ci`) runs on main at fixed times, about every 6 hours while there are new merges (Villem,
   8 Dec 2026, #608); a red main is fixed before anything else merges. Villem reviews outcomes in the
   daily digest, not every PR. Summaries lead with: what changed, which scenarios prove it, what
   is not covered.

**One heavy run at a time.** During development run only the touched module's tests
(`dotnet test tests/<Project> --filter ...`); never two whole-solution or CI runs on the machine at once.

**Definition of done:** spec scenarios pass; fast CI passes on the PR head, and full CI on main
after the batch; property tests for touched invariants pass;
simulate works for new commands; generated contracts are up to date; no new warnings; reviewer
findings resolved; the system documentation describes the change; the design doc is updated if a
decision changed.

**System documentation (Villem, 3 Dec 2026, #446).** `docs/system/` says how the system is built
today: `README.md` and `architecture.md` for the whole, `components/<X>.md` for each
`src/NewDay.<X>/` project and `components/Web.md` for `web/src/`, and the generated
`reference/` (commands, events and queries from the contracts; `python3 tools/system-docs.py
generate` (`py -3` on Windows), never by hand). A PR that changes a component updates its page in the same PR, or each
commit that changes nothing the page describes carries `Docs-Not-Needed: <reason>` (it exempts only that commit). Local CI and
the git pre-push hook (`bash tools/install-hooks.sh` once per clone) enforce it. The design doc
stays the source of intent; `docs/system/` is the record of what was built. When they disagree,
say so in the PR and ask.

## Invariants that must always hold (property-tested)

- Every journal entry sums to zero; no updates or deletes on ledger tables; no postings into
  closed periods.
- Replaying events rebuilds identical state; replaying costs gives the same result to the cent.
- Inventory account balance = value of stock on hand. WIP = value of open production orders.
  Goods received not invoiced = receipts not yet invoiced.
- Running cost adjustment twice changes nothing.
- Invoice numbers are gapless and unique per series under concurrency and retries.
- Subscribers see every event exactly once; events of the same stream, number series or setting
  arrive in commit order (unrelated commands may arrive in transaction-id order).

## Code standards

- C# on .NET 10 (LTS), nullable reference types on, warnings as errors.
- Money is `decimal`, never `double`. Amounts at currency precision, unit costs at 6 decimals.
  Dates are `DateOnly`; timestamps are UTC `DateTimeOffset`.
- Commands and events are `sealed record`s. Errors are typed with a stable code, the field, the
  rule and a suggested next command.
- PostgreSQL 17+. Integration tests use Testcontainers, never a shared database.
- Prefer existing, well-maintained libraries over building our own: every line we don't write is
  a line Villem doesn't have to trust.

## Dependencies

- Allowed licences in shipped code: MIT, Apache-2.0, BSD, PostgreSQL. Anything else (GPL, AGPL,
  SSPL, BUSL, commercial) needs Villem's explicit approval.
- No dependency on paid software for core features (e.g. reporting must not require Power BI).
- Build-time-only tools that never ship in the product (e.g. CSS tooling pulled in by Vite) may
  also be MPL-2.0 or BlueOak-1.0.0 (Villem, 5 Nov). Anything that ships stays on the list above.
- New dependencies are listed in the PR description with licence and why.

## Git and GitHub

- Repo: `integrated-ee/newday-erp` (public since 10 Dec 2026; the earlier history is in the private archive). Never commit to `main`; work on a feature branch
  `<type>/<issue>-<short-name>` and merge through a pull request (squash).
- Conventional commit messages (`feat:`, `fix:`, `docs:`, `test:`, `chore:`, `refactor:`).
- **Standing authority (Villem, 2026-11-05):** agents push feature branches, open PRs and merge
  to `main` when CI passes and `code-reviewer` findings are resolved. Never force-push, never
  rewrite history, never touch production or secrets.
- **Delegation (Villem, 5 Nov):** the orchestrator decides design and technical questions itself
  and logs each on the pinned issue "Decisions to review" (#194); Villem reviews later. Still
  escalate: spending money, production, anything legally binding, reversing Villem's own decisions.
- **Escalate with `needs-villem`** (question + recommendation in a comment, remove
  `in-progress`, move on): design doc decisions, dependencies outside the allowed licences,
  anything that costs money, security choices, scope changes, and changes to `CLAUDE.md`,
  `.claude/agents/`, `.github/` or `tools/merge-when-green.sh`. Only Villem adds
  `villem-approved`; the merge gate refuses those paths, `docs/specs/` and the design doc's
  Markdown pages (`docs/design/*.md`) without it.
- This project-level authority takes precedence over the general "ask before pushing" rule in
  Villem's personal settings, for this repository only.
- Commit messages end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`; PR bodies
  end with `🤖 Generated with [Claude Code](https://claude.com/claude-code)`.
- No secrets in the repo, ever. Local settings go in `*.local.json` / `.env` (git-ignored).

## Environment

- Windows 11, PowerShell 7 by default; Git Bash available for POSIX scripts.
- .NET SDK 10 and Docker are installed. Check a port is free before starting a server.
- **Local first.** The whole system must run on a laptop with Docker and one command
  (`aspire run`), with no Azure account. Azure-specific code (blob storage, secrets, telemetry
  export) sits behind an interface with a local implementation. External services (RIK, X-tee,
  Business Register, EMTA) have local fakes by default. Never add a dependency that needs Azure
  to start a service or run a test.

## Where things go

- `docs/spikes/` — spike plans and results (throwaway code lives in `spikes/`, never in `src/`).
- `docs/specs/` — approved scenario specs per epic.
- `docs/design/` — the design doc (a change to a decision in it is Villem's: `needs-villem`), the
  visual language and the web app's screenshots.
- `docs/system/` — how the system is built today, per component (#446); `reference/` is generated.
- `tools/` — `ready_issues.py` (what can start), `merge-when-green.sh` (the merge gate),
  `local-ci.sh` (the CI checks, run locally), `system-docs.py` (system documentation check and
  reference generator), `install-hooks.sh` (git hooks).
- `docs/adr/` — short decision records for anything decided in code that the design doc does not
  already cover; link them from the PR.
- `src/` and `tests/` — product code, created when the kernel build starts.
