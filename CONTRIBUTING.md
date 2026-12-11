# Contributing to New Day ERP

Thank you for looking. New Day ERP is built by a small team: a product owner who reviews outcomes, and AI coding
agents that write most of the code. Nobody can read every line, so correctness is carried by tests. Every rule below
follows from that, and a change from outside the team is held to the same rules.

## Before you start

- **Sign the contributor licence agreement.** Contributions from outside the team are accepted under the
  [contributor agreement](docs/contributor-agreement/README.md): you keep your copyright and give the project a
  licence. How to sign, as a person or for an organisation, is in its README. A pull request is merged only after it
  is signed.
- **Open an issue first** for anything larger than a typo, so that the behaviour can be agreed before code is
  written. A change of behaviour needs a spec: the scenarios (given these events, when this command, then these
  events or this error) in the epic's spec under [`docs/specs/`](docs/specs/).
- **Security problems** are not reported in issues: see [SECURITY.md](SECURITY.md).

## Build and test

You need the .NET 10 SDK, Docker (running) and Node.js 22.15 or newer. [README.md](README.md) starts the whole system
with one command; [docs/developing.md](docs/developing.md) covers building, testing, the layout of the code and how a
module is written.

While you work, run the tests of the projects you touched (`dotnet test tests/<Project>`). Before a pull request,
`tools/local-ci.sh --fast <commit> --no-status` builds everything and runs the touched projects' tests on a clean
checkout, as the merge gate does (`--no-status` keeps it from recording a commit status on GitHub, which needs write
access). The Python tools are run as `python3` on Linux and macOS and as `py -3` on Windows.

## The rules every change follows

The reasons are in the design doc ([`docs/design/`](docs/design/README.md)); how they are enforced is in
[docs/process.md](docs/process.md). In short:

1. **Commands, not table writes.** Every state change is a typed command; only the kernel writes rows.
2. **Deterministic core.** Handlers, validators and the other hooks are pure: no I/O, no clock, no randomness, no LLM
   in posting, costing, numbering or period close.
3. **Everything can be simulated.** Simulate and commit run the same code path.
4. **Corrections by reversal.** Posted entries are immutable; every posting and settlement command has a compensating
   command.
5. **One contract.** REST, MCP tools, UI metadata and JSON Schemas are generated from the C# command and event
   records; never write a second definition by hand.
6. **Same hooks for every module.** Our modules run in-process; partner code will run as sandboxed WebAssembly through
   the same hooks (planned, not built yet).
7. **Untrusted input stays out of decisions.** Text from emails, PDFs and e-invoices is reduced to fields before
   anything chooses a command.
8. **Country-neutral core.** Countries are localization modules; the core never names a country, authority or
   format.

## How a change is made

How work is specified, tested, reviewed and merged is in [docs/process.md](docs/process.md). The parts that matter
for a pull request:

- **Tests first.** The scenario tests are written from the spec before the implementation, and a test is not edited
  to make it pass. If a test is wrong, say so in the issue.
- **Same pull request, same documentation.** A change to a component updates its page under
  [`docs/system/`](docs/system/README.md). The reference pages there are generated
  (`python3 tools/system-docs.py generate`), as are the contracts under `contracts/`.
- **Dependencies.** Prefer a well-maintained library to code of our own. A new dependency that ships must be under
  MIT, Apache-2.0, BSD or the PostgreSQL licence; name it in the pull request with its licence and why it is needed,
  and run `python3 tools/third-party-notices.py generate` to update [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Code.** C# on .NET 10 with nullable reference types and warnings as errors. Money is `decimal`, dates are
  `DateOnly`, timestamps are UTC `DateTimeOffset`. Commands and events are `sealed record`s; errors carry a stable
  code, the field, the rule and a suggested next command.
- **Commits.** Conventional commit messages (`feat:`, `fix:`, `docs:`, `test:`, `chore:`, `refactor:`) on a branch
  named `<type>/<issue>-<short-name>`. Pull requests are squash-merged.
- **Data.** Examples, specs and tests use invented companies, people and amounts, never real ones. No secrets in the
  repository.

## Licence

New Day ERP is licensed under the GNU Affero General Public License, version 3 only ([LICENSE](LICENSE)). A contribution is
accepted under the [contributor agreement](docs/contributor-agreement/README.md).
