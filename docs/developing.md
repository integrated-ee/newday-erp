# Developing New Day

How to start the stack and take a first walk through it is in `README.md` at the root of the repository. This page is for people and
agents who change the code. How work is specified, tested, reviewed and merged is in [process.md](process.md); the
rules every change follows are in `CLAUDE.md` at the root of the repository.

## The local stack in more detail

`dotnet run --project src/NewDay.AppHost` (or `aspire run`) starts, in Docker, PostgreSQL 17 (data kept in the
`newday-postgres-data` volume), Gotenberg (PDF rendering) and Mailpit (catches email), then the server and the web
app. Logs, traces and metrics of every service show up in the Aspire dashboard. The server listens on
http://localhost:5180: `/` lists the installed modules and country packs, `/health` is readiness (includes the
database), `/alive` is liveness.

Secrets never go in the repository. The PostgreSQL password is generated once and kept in the AppHost's user secrets.
Anything the server needs is read as `Secrets:<name>`:

```
dotnet user-secrets --project src/NewDay.Server set "Secrets:<name>" "<value>"
```

Local stand-ins for cloud services: blobs go to a folder (`Storage:BlobRoot`, default `.data/blobs` under the server's
content root), secrets come from user secrets or environment variables, telemetry goes over OTLP to the Aspire
dashboard. The e-invoice operator and the tax authority's filing service have local fakes selected by configuration;
there is no real connection to either yet. Mailpit's web page (every email the server sent) opens from the dashboard.

`Web:UseMock=true` in the AppHost's configuration runs the web app on its built-in mock API instead of the server (UI
work without the server).

### Sign-in for clients

The token service (OpenIddict) runs inside the server. In Development it seeds the tenant `dev` with two users and no
passwords: `admin@dev` (Admin, every company) and `accountant@dev` (Accountant, the demo company only). Clients sign in
with OAuth authorization code + PKCE (S256):

- Web app: client `newday-web`, redirect `http://localhost:5173/signin-callback`.
- MCP clients (Claude and others): client `newday-mcp`, loopback redirect `http://127.0.0.1:<any port>/callback`; the
  user approves the agent once on a consent page. MCP clients find the token service from
  `http://localhost:5180/.well-known/oauth-protected-resource/mcp`.
- Integrations: client credentials with client `newday-dev-service`, after setting its secret:
  `dotnet user-secrets --project src/NewDay.Server set "Secrets:identity-dev-service-client-secret" "<value>"`.

`GET /api/identity/me` with the access token shows the tenant, companies and scopes. In Development the signing keys
live in memory, so tokens end when the server restarts and the web app and MCP clients sign in again.

Scopes, roles and the rules behind them: [adr/0003-identity-slice-1.md](adr/0003-identity-slice-1.md) and
[adr/0014-identity-commands-and-entra-sign-in.md](adr/0014-identity-commands-and-entra-sign-in.md).

## Build and test

```
dotnet build NewDay.slnx -warnaserror
dotnet test NewDay.slnx
```

Some tests start PostgreSQL 17 with Testcontainers, so Docker must be running. The whole solution takes long; while
working, run the tests of the project you touched (`dotnet test tests/<Project>`). During development CI runs locally:
`tools/local-ci.sh --fast <commit>` is the gate for a pull request and `tools/main-ci.sh` is the full run on main
([process.md](process.md)).

### Tests on GitHub's runners

`tools/remote-test.sh` runs tests of a pushed branch on GitHub's standard runners instead of this machine (free for
the public repository, 20 jobs at a time; Villem, 22 Dec 2026), waits for the run and prints what failed:

```
tools/remote-test.sh <branch> NewDay.Modules.Sales.Tests --filter "FullyQualifiedName~CreditMemo"
tools/remote-test.sh <branch>                # every test project, and the build and package checks
tools/remote-test.sh <branch> none --web     # only the web build, unit tests, mock e2e and acceptance test
```

It starts `.github/workflows/ci.yml` by hand on the branch (`gh workflow run ci.yml --ref <branch> -f projects=...
-f filter=... -f web=true` does the same without waiting). Each test project runs in a job of its own: built in
Release with warnings as errors with a pinned .NET SDK (10.0.116, raised on purpose), tested with the trx logger,
PostgreSQL in Docker on the runner. The NewDay.Localization.EE.Tests job downloads the official e-arve 1.2 XSD, checked
by its SHA-256 and never committed, so the schema tests run (#339). With no project named, every test project of every
solution runs (NewDay.slnx and the spikes; the run fails if a project named `*.Tests` is left out), with a job that
builds every solution and runs the vulnerable-package, system reference and third-party notices checks. The script
prints a line per job, the failed tests of a failed test job (from the `summary.txt` it uploads beside its `.trx`) and
the end of the log of any other failed job, and exits 1 when anything failed. A job that ran no test (#455) or skipped
a PostgreSQL test fails, so `--filter` needs named projects: a named project in which the filter selects no test
fails. When no test starts or ends for 10 minutes, the job stops and names the tests that had begun (#980). A run of
every project takes about 16 minutes, none of it on this machine. The run tests the branch's head on GitHub with the
branch's own `ci.yml`, and posts no commit status: the merge gate still takes local CI.

Performance targets (e.g. simulate p95 under 100 ms) are tests with the trait
`Category=Performance`. They are skipped in the normal run, which keeps only lenient smoke bounds.
Run them on a quiet machine:

```
NEWDAY_PERFORMANCE=1 dotnet test tests/NewDay.Kernel.Postgres.Tests --filter "Category=Performance"
```

The walk of the README is also an automated acceptance test, on a throwaway database (needs Docker):

```
cd web && npm ci && npx playwright install chromium && npm run test:e2e:real
```

When a shipped dependency changes (a NuGet package of the server or a production npm package of the web app),
regenerate the third-party notices after restoring the server project. This writes `THIRD-PARTY-NOTICES.md` and the
server's licence texts, `src/NewDay.Server/THIRD-PARTY-LICENSES.txt`; `check` fails when either is out of date or a
licence is not on the allowed list. (The web app's licence texts are written by `npm run build` from `node_modules`.)

```
dotnet restore src/NewDay.Server
python3 tools/third-party-notices.py generate
```

## Layout

One page per project in `src/`, with what it does and how it is built today, is in
[system/README.md](system/README.md). `NewDay.Architecture.Tests` fails the build if a core project references a
localization project or mentions a country, authority or format; the list of terms is in `CountryTerms.cs`.
For building third-party WebAssembly plugins, partner modules and UI extensions (Rust or TypeScript/JavaScript), see
[Partner SDK & Developer Guide](partner-sdk/index.md) and `tools/NewDay.PluginCli`.

## Contracts, REST and MCP

Every command record is the one definition of its contract. At startup the server generates from
the installed modules' records:

| Surface | Where |
| --- | --- |
| Execute or simulate one command | `POST /commands/{name}`, `POST /commands/{name}/simulate` |
| Simulate or execute a plan (several commands, atomically) | `POST /simulate`, `POST /plans` |
| OpenAPI 3.1 | `GET /openapi/v1.json` |
| UI metadata (labels en/et, hints, fields, schemas) | `GET /contracts` |
| MCP server for agents (one tool per command, plus `simulate` and `explain`) | `/mcp` (Streamable HTTP) |

The shipped contracts are checked in under `contracts/`; a test fails when they drift from the code.
After changing a command or event record, regenerate them and commit the diff:

```
NEWDAY_UPDATE_CONTRACTS=1 dotnet test tests/NewDay.Contracts.Tests
```

To try the MCP server locally, run the stack, add `http://localhost:5180/mcp` as an MCP server in a client on your
machine (Claude Code: `claude mcp add --transport http newday http://localhost:5180/mcp`) and sign in as a development
user.

## Writing a module and its tests

A command is a `sealed record` deriving from `Command`, with a `[ContractName("module.verb-noun")]`.
Its handler is a pure function `(command, IReadContext) -> Decision`; it reads state only through
the context, which records the read set. Register everything in an `IModule`.

Tests use the scenario DSL. Every `When` simulates and executes the plan and fails if they differ:

```csharp
Scenario.For(new ToyModule())
    .Given(ToyModule.Account("A1"), new AccountOpened("A1", "Alice"))
    .When(new Deposit(Guid.NewGuid(), "A1", 100m))
    .ThenEvents(new Deposited("A1", 100m))
    .ThenLines(("1000", 100m), ("2000", -100m))
    .ThenLedgerBalances();
```

Property tests generate random command sequences with CsCheck and check that the ledger balances,
replaying the events rebuilds the same state, and simulate equals execute:

```csharp
KernelProperties.Check(() => new InMemoryKernel(new ToyModule()), commandGen, invariant: kernel => { ... });
```

`tests/NewDay.Kernel.Tests/Toy/` is a complete small module that uses every feature.

Every committed command gets an audit record (actor, on-behalf-of, time, provenance, reads). Explain
walks from a balance, entry, line or document back to the entries, commands, actors and evidence;
a module adds facts to its own lines with `builder.Explain(ILineExplainer)`. See
`docs/adr/0002-audit-and-explain.md` and `tests/NewDay.Kernel.Tests/Audit/`:

```csharp
var explanation = await kernel.Explainer().ExplainAsync(context,
    new ExplainRequest(new BalanceTarget("1200", new PartyRef("customer", "C"))));
```

Master data and settings are versioned records, not event streams: a handler saves the whole new
state, every version is kept with its command, history lists each change, and `record.restore-version`
(or a module's own command built with `MasterData.Restore`) sets a record back. Validation data that
spans streams (credit used, stock on hand) is a synchronous projection updated in the commit; views
and reports read asynchronous read models that a projector folds from the event log and can rebuild.
See `docs/adr/0006-master-data-projections-simulate.md`:

```csharp
builder.Record<Customer>("customer")
       .SyncProjection<InvoicePosted, CreditUsed>("sales.credit-used", e => e.Customer, CreditUsed.Apply)
       .ReadModel<OpenInvoice>("sales.open-invoices", version: 1, OpenInvoices.Apply);
return Decision.Save(StreamId.For("customer", id), customer with { Name = c.Name });
```
