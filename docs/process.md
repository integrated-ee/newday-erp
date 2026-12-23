# How New Day ERP is built

The team is Villem (product owner, reviewer) and Claude Code agents. The process is built so
agents can work independently and in parallel, and Villem's time goes to decisions and specs,
not to approving every change. Correctness is carried by tests and CI, not by reading code.

## Roles

| Role | Who | Does |
| --- | --- | --- |
| Product owner | Villem | Approves specs per epic, makes decisions flagged `needs-villem`, runs pilots and go/no-go |
| Orchestrator | The main Claude Code session | Picks ready issues, prepares worktrees, runs the agents for each issue in order, merges on green, writes the daily digest |
| Test author | `test-author` agent | Writes tests from the spec and public signatures only |
| Implementer | `implementer` agent | Makes the tests pass, opens the PR |
| Reviewer | `code-reviewer` agent (Opus) | Independent review of every PR before merge |

Subagents cannot start other subagents, so the orchestrator runs the three agents for an issue
one after another in the same worktree.

## The flow

1. **Ready.** An issue is ready when it is open, has a milestone other than Later, is not an
   epic, is not labelled `needs-villem`, `villem`, `decision` or `in-progress`, and every issue
   under "Depends on" is closed as completed. `python tools/ready_issues.py` lists them.
2. **Spec.** Product code needs approved scenarios in `docs/specs/<epic>.md`. If they are missing,
   the orchestrator writes the next batch for the epic as one PR; Villem approves it by adding the
   `villem-approved` label. Spikes, tooling, CI and docs need no spec.
3. **Worktree.** The orchestrator labels the issue `in-progress` and creates
   `git worktree add ../newday-erp-wt/<issue> -b <type>/<issue>-<short-name> origin/main`.
4. **Spec review.** Before `test-author` starts, `code-reviewer` reviews the issue's scenarios and
   the spec section they come from, for privacy, security and design problems: personal data
   stored or logged (and how: an unsalted hash of a registration number is still personal data),
   trust boundaries and untrusted input (design rule 7), country-specific logic in the core,
   corrections that are not reversals, anything that cannot be simulated, decision rules that are
   not replaceable (every business decision rule names its slot and built-in default, and every
   replaceable function its command input for outside apps; #549, ADR 0041), and conflicts with the
   design doc. Findings are fixed in the spec (or escalated with `needs-villem` when they change
   an approved decision) before tests are written: on #409 an unsalted hash of a registration
   number was found only at code review, after tests and code were built on it, and cost two
   extra rounds. Tooling, CI and docs issues without a spec skip this step.
5. **Tests.** `test-author` writes the tests in that worktree from the spec and signatures and
   commits them.
6. **Code.** `implementer` makes them pass, pushes and opens the PR with `Closes #n`.
7. **Review.** `code-reviewer` reviews the PR once, on the finished diff. The orchestrator sends
   blockers and majors back to the implementer, who fixes them; a second full review only when the
   fix changed the design, otherwise the orchestrator checks the findings are resolved.
8. **Merge.** `tools/merge-when-green.sh <pr>` merges when CI is green on the latest main: fast CI
   on the PR's head, full CI on main at fixed times (below). CI runs locally during development
   (`tools/local-ci.sh`, Villem 2 Dec 2026); GitHub Actions run only by hand. The orchestrator
   removes the worktree. Several PRs ready at once are merged as a batch (below).

Up to **3 issues run in parallel**, preferably in different workstreams. If an agent stops on a
decision, the issue gets `needs-villem` (and loses `in-progress`) and work moves on.

## Fast CI on PRs, full CI on main

Villem, 3 Dec 2026 (#422): a full local CI run takes 10–12 minutes of machine time and only one
runs at a time, so it is no longer run on every PR head.

- **Which script decides (#459).** The merge gate runs origin/main's own `local-ci.sh`, never the copy in the
  checkout it starts from. Every status the script posts starts with `[ci <blob id>]`, and the gate accepts only a
  success whose description names main's current script, so a stale or modified copy is never trusted and the gate
  runs CI again (the tag is a label, not a signature: it guards against accidents, not against a forged status). A
  failure blocks whatever script posted it. The gate refuses to run unless it is itself origin/main's copy: run it
  from an up-to-date main checkout. A change to
  `local-ci.sh` is therefore gated by main's rules and first exercised by `main-ci.sh` after it merges.
- **PR gate: `tools/local-ci.sh --fast <sha>`** (about 5 minutes), status `local-ci-fast`. It
  builds NewDay.slnx in Release with warnings as errors and runs only the touched projects' own
  tests (Villem, 8 Dec 2026, #608): a changed test project; `tests/NewDay.X.Tests` and
  `tests/NewDay.X.*.Tests` for a changed `src/` or `tools/` project `NewDay.X`; Kernel.Tests and
  Kernel.Postgres.Tests for a kernel project; Host.Tests for Server, Host and ServiceDefaults; and
  `NewDay.Architecture.Tests` always. `NewDay.Contracts.Tests` runs whole when the contracts can
  have changed (`contracts/`, `src/NewDay.Contracts*`, the generated `docs/system/reference/`), and
  otherwise, for any changed `src/*.cs`, its drift and schema classes and the changed modules'
  contract classes, so a command record changed without regenerating still fails. When the contracts can have
  changed it also runs the demo tool's API-target classes of `NewDay.DemoData.Tests` (#635: the tool reads the API
  over HTTP, so no project reference selects it), in their own stage with PostgreSQL (unless the whole project
  already runs with PostgreSQL); `tools/test-fast-select.sh`
  checks the selection without running anything. Projects that
  depend on a changed project are left to the scheduled full run; `NEWDAY_CI_FAST_DEPENDENTS=1`
  selects them as before. It runs the PostgreSQL (Testcontainers) tests when the PR
  touches the core (`src/NewDay.Kernel*`, `src/NewDay.Host`, `src/NewDay.Server`), PostgreSQL
  code, or a read-model or projection registration, and skips them for module-only logic changes
  and for web, docs and tools changes; the log and the status description say which and why. A changed
  test file of a project whose tests need PostgreSQL still runs with it, in a stage of its own (#965):
  the changed test classes, or the whole project when a helper, a base class, test data or a class that
  other files name changed. A project that links in a changed file of another one runs too. When
  they are skipped, a test whose class fixture needs PostgreSQL fails with the fixture's skip, and so
  does a CsCheck `Sample`/`SampleAsync` property whose samples reach PostgreSQL (its "Set seed"
  failure wraps the skip; any other CsCheck form stays a real failure). The gate accepts exactly
  those failures. CsCheck reports only its smallest failing sample, so when that sample is the skip,
  failures of other samples show only in the full run on main. `tools/test-postgres-skips.sh`
  checks that on made-up result files, in the form Windows writes and the form macOS and Linux
  write (#667). It
  skips the vulnerable-package scan unless packages can have changed, the web unit tests unless
  `web/` or `contracts/` changed, and the e2e tests always. The script's header lists the exact
  rules.
- **Scheduled run: `tools/main-ci.sh`** runs the full local CI (status `local-ci`) on the head of
  `origin/main` at fixed times, not after every batch (#608): about every 6 hours while there are
  new merges (at night about 01:00 and 06:00), with no other heavy run on the machine. The
  orchestrator starts it at those times; nothing schedules it automatically. It appends the
  result to `~/.newday-ci/main-green.txt`. A failure is bisected to the merges since the last green run.
  Before the timed demo data runs (DD60, DD99, DD114, 10 minutes each) it reads the machine's load
  (#916): above the number of cores (1-minute average; `MAIN_CI_MAX_LOAD`) it warns and waits up
  to 30 minutes (`MAIN_CI_LOAD_WAIT`, in seconds) for the load to fall, then runs them anyway. It
  never skips them and never changes their limits, and the duration it records leaves the wait out.
  The load goes in their log and summary, and each test prints its stages' times and the load during
  its run, so that a slow run can be told from a loaded machine (DD114 took 23 minutes under a load
  of 45 to 100 on 10 cores, 6 quiet, #902).
- **A red main is fixed first.** When the scheduled run fails, nothing else merges until a fix is
  merged and `tools/main-ci.sh` passes again.
- **Test projects at a time (#802).** `local-ci.sh` runs one test project per 8 GB of memory (at most one per core,
  at least 2) instead of one per core: with 16 at once a 32 GB Windows machine ran out of memory and PostgreSQL
  timed out.
  `NEWDAY_CI_TEST_PROJECTS` overrides it.
- **One heavy test run on the machine at a time** (a gate, `main-ci.sh` or a whole test project).
  Three at once overheated the Mac on 8 Dec 2026 (89 thermal emergency sleeps, main red with
  timing failures). While developing, agents run only the spec's scenario classes with `--filter` (for example
  `dotnet test tests/NewDay.Modules.Sales.Tests --filter "FullyQualifiedName~CreditMemo"`), never
  the whole solution: local CI is the whole-solution run, and two whole-solution runs at once
  make tests time out (#394) and run out of PostgreSQL connections (#395).
- **GitHub's API limit (#966).** GitHub allows the account 5,000 REST calls an hour. When they are used up,
  `merge-when-green.sh` and `local-ci.sh` say so and wait for the reset, 30 minutes at most; `remote-test.sh` waits
  as long as it takes. A result that could not be posted is kept in `~/.newday-ci/unposted`; running the gate
  again posts it and does not run the tests again. A gate that does not merge says so in its last line.
  `tools/test-rate-limit.sh` checks this with a fake `gh`.
- The gate (`tools/merge-when-green.sh`) accepts `local-ci-fast` or `local-ci` on the exact head,
  but never merges a head whose full `local-ci` failed.

## Keeping branches up to date and merging in batches

Every merge to `main` changes the generated contract files (`contracts/*.json` start with a
`"version": "sha256:..."` of the whole contract), so every open PR that changed a contract
conflicts with it, and every merge of `main` into a branch makes its local CI run again.

**`tools/merge-main.sh <worktree> [--push | --no-build]`** brings a branch up to date: it merges `origin/main`
into the worktree's branch. When the only conflicts are in generated files (`contracts/*.json`,
`tests/NewDay.Contracts.Tests/Snapshots/`, `web/src/api/generated/`) it takes main's side,
regenerates them from the merged code (`NEWDAY_UPDATE_CONTRACTS=1` on the contract drift tests,
then `npm run contracts:generate`), checks that a second contract run is clean, builds the solution
in Release with warnings as errors, and commits the merge. A conflict in any other file stops it
with the list of files and the merge in progress. A clean merge is built before it is committed,
too. It pushes only with `--push`. `.gitattributes` marks the generated files `merge=binary` (a
built-in git driver; no local configuration needed), so git never writes conflict markers into
them. `--no-build` does all of that except the Release build, for when the machine must stay quiet:
it commits the merge, says at the end that the build is still to do, and never pushes
(`--no-build --push` is refused); a later run with `--push` finds main merged and builds before it
pushes. Its git commands that write the index wait while another git command holds `index.lock`,
for up to `MERGE_MAIN_LOCK_WAIT` seconds (default 60), then stop and name the lock; the script never
removes a lock (#892). It merges the commit `origin/main` named when it fetched, and a merge it did
not start (a person's, another agent's) is never taken for its own, committed or aborted: it stops
and leaves it as it is.
`tools/test-merge-main.sh` checks the script on throwaway repositories with fake `dotnet`, `npm`
and `python3`.

**Merge ready PRs in batches.** When several PRs are reviewed and ready, do not merge one, let
the others go stale, and run CI on each again and again. Either:
- **In a row:** for each PR in turn, `tools/merge-main.sh <worktree> --push` (main as it is
  now, including the PRs merged just before), then `tools/merge-when-green.sh <pr>`, which runs
  one fast CI on that head and merges it. Then the next PR. Start with the PRs least likely to
  conflict with the rest. After the batch, `tools/main-ci.sh`; or
- **Integrated:** merge several PRs into one integration branch, resolve the cross-PR conflicts
  and fixes once, run full local CI once and merge that branch, closing all of them (as #385 did for
  the night of 2–3 Dec). Use this when the PRs touch the same files or there are many of them.

Local CI writes each stage's start time and duration into its log (`~/.newday-ci/<sha>.log`,
`<sha>.fast.log` for fast runs) and ends with a one-line timing summary. On a machine with at least 32 GB of memory and Docker with
at least 12 GB, two runs can go at once (`NEWDAY_CI_SLOTS` overrides the number); each run uses
its own e2e ports.

## Villem's gates

| Gate | When | How |
| --- | --- | --- |
| **Specs, per epic** | Before an epic's product issues start | One PR under `docs/specs/`; Villem adds `villem-approved` |
| **Rules and gates** | Any change to `CLAUDE.md`, `.claude/agents/`, `.github/` or the merge gate | Same label; the merge gate refuses these PRs without it |
| **Design doc** | Any change to its pages, `docs/design/*.md` (not the screenshots) | Same label; the merge gate refuses these PRs without it |
| **Approved tests** | A PR changes or deletes a test file already on `main` (outside `spikes/`) | Same label; adding new tests needs none |
| **Decisions** | Whenever an agent hits one | `needs-villem` with the question and a recommendation; agents move on |
| **Releases and pilots** | End of each release | Go/no-go issues |

Only Villem adds `villem-approved`. Agents escalate only: a change to a decision in the design
doc; a dependency outside MIT, Apache-2.0, BSD or PostgreSQL; anything that costs money; security
choices; scope changes; the protected paths above. Everything else they decide, and record
anything non-obvious as an ADR in `docs/adr/`.

The design doc lives in the repository, in `docs/design/` (`README.md` there lists its five parts;
#659). It changes through a pull request. One that changes a decision carries `needs-villem` with
the question and a recommendation and is not merged until Villem has answered on it. Its Markdown
pages (`docs/design/*.md`, not the screenshots) are protected paths (Villem, 10 Dec 2026, #690): the
merge gate refuses any change to them without `villem-approved`, a correction such as a broken link
included.

## Standing authority (granted by Villem, 2026-11-05)

In this repo agents may push feature branches, open pull requests, and merge to `main` when CI
passes and reviewer findings are resolved. Never force-push, never rewrite history, never touch
production or secrets. Villem can revert anything from the digest.

## Daily digest

Once a day, as a comment on the pinned "Digest" issue:
- merged PRs, each with the scenarios and invariants that prove it
- decisions waiting for Villem (`python tools/ready_issues.py --villem`)
- what is in progress and what is next

## CI

`.github/workflows/ci.yml` runs only by hand (GitHub Actions stopped running on PRs and `main` on
2 Dec 2026), on GitHub's standard runners, which are free for the public repository (Villem, 22 Dec
2026). `tools/remote-test.sh <branch> [<test project>...] [--filter <expr>] [--web]` starts it on a
pushed branch, waits and prints what failed ([developing.md](developing.md#tests-on-githubs-runners)).
With no project named it builds and tests every solution, one job per test project (Testcontainers
runs on the Linux runner), and fails on high or critical vulnerable packages; a job that ran no test
fails (#455). It posts no commit status. Long load tests are run on demand or nightly, never per PR.

GitHub's free plan has no branch protection for private repositories, so
`tools/merge-when-green.sh` is the gate: it refuses protected paths without `villem-approved`,
brings a branch that is behind main up to date (with GitHub's update-branch, which fails on
conflicts: then run `tools/merge-main.sh`) and runs CI again, and merges only the head
commit CI tested. CI is `tools/local-ci.sh`: the checks of `.github/workflows/ci.yml` on a clean
worktree of the commit, recorded as the `local-ci` commit status (GitHub Actions are paused during
development; the workflow can still be run by hand). CI also fails if a project is missing from a solution or no tests ran. The GitHub Team plan would let GitHub enforce it
(open decision in the Platform tab).

## Branches and commits

`<type>/<issue>-<short-name>`, e.g. `feat/23-command-bus`. Conventional commits. Squash merge.
One PR per issue; small related issues may share one PR that closes all of them.
