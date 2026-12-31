# Server (`src/NewDay.Server`)

> The executable and composition root. It picks the modules and country packs this distribution ships, registers the
> channels and scheduled inputs that need concrete implementations (e-invoice operator, tax authority, exchange rates),
> seeds the demo company in development, and runs the [Host](Host.md). It is the only product project that names
> country packs (`NewDay.Localization.EE`, `NewDay.Localization.EU`) and business modules. It holds no domain logic.
> Locally it is started by `NewDay.AppHost` (.NET Aspire) with the shared `NewDay.ServiceDefaults`; those two have no
> pages of their own and are described here.

**Specs:** [slice-2/currencies](../../specs/slice-2/currencies.md) (X57 exchange rate sources, X66 the `ecb-rates`
schedule), [slice-3/tax-returns](../../specs/slice-3/tax-returns.md) (K56 filing channels),
[slice-3/e-invoicing](../../specs/slice-3/e-invoicing.md) (local operator),
[slice-4/contracts](../../specs/slice-4/contracts.md) (C32 scheduled billing),
[slice-2/purchases](../../specs/slice-2/purchases.md) (P59, P60 demo vendors and pack upgrade),
[vat-from-item](../../specs/vat-from-item.md), [vat-treatment-person-only](../../specs/vat-treatment-person-only.md),
[e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md) (decisions 35 to 38: a server with additional modules, required channels).
**ADRs:** [0001 solution foundation](../../adr/0001-solution-foundation.md),
[0008 slice 1 read surface](../../adr/0008-slice1-read-surface.md) (item 9: demo seed environments).
**Reference:** none of its own; the commands are the modules' (see [reference](../reference/README.md)).

## Concepts

- **Distribution**: the list of modules one server build ships, in hook order (`Distribution.Modules()`). The contract
  drift test generates `contracts/` from the same list, so the checked-in contracts are the shipped ones.
- **Composition root**: `ServerApp.Build` — the host builder plus what only the executable may decide. `ServerApp.RunAsync`
  is everything the program does, the modes below included; `Program.cs` only calls it.
- **Demo company**: the Estonian company `DevTenant.DemoCompanyId` in the dev tenant, created through ordinary kernel
  plans.
- **Local stand-ins**: the e-invoice operator (`LocalOperatorChannel`), the tax authority channel
  (`LocalEmtaFilingChannel`) and fixed exchange rates (`FixedExchangeRateSource`), used without network or credentials.

## Streams and state

None of its own. The demo seed writes through the kernel only (plans from `EstonianDemoCompany` in
`NewDay.Localization.EE`).

## Commands

None of its own. The demo seed executes these plans (all idempotent: a restart is a duplicate):

| Plan | Actor | What it does |
|---|---|---|
| `EstonianDemoCompany.Plan` | system (`seed`) | Creates the company, its current fiscal year and the Estonian pack. On `company-exists`, it probes earlier years with simulate (up to 10 back, stopping at the first year without `company-fiscal-year-gap`) and opens each year up to today. |
| `CurrentPackPlan` | system | Upgrades a company on an older Estonian pack (P60); `setup-pack-already-applied` means up to date. |
| `EuPackPlan` | `admin@dev`, scope `setup.admin` | The EU pack and its daily `ecb-rates` schedule (X66). Runs as a person because a schedule runs as the principal who saved it. |
| `EInvoicingPlan` | `admin@dev`, scope `setup.admin` | E-invoicing through the local operator. |
| `DemoDataPlan` | `admin@dev` | Demo customers and a USD rate (R1). |
| `DemoVendorsPlan` | `admin@dev` | Demo vendors (P59). |
| `DemoTreatmentsPlans` | `admin@dev` | One plan per demo party: its VAT treatment. Only a person puts a treatment in effect (vat-treatment-person-only decision 11). |
| `DemoProjectsPlan` | system | Calendar, resources, WIP accounts and setup, and a project for the first demo customer (services J68). |

Plans run as `admin@dev` carry the provenance reason "Development seed of the demo company." (a person's settings need a
reason). A plan refused because an earlier seed version created the data is logged as a warning (event 5711), not
retried.

## Events

None.

## Read side

None of its own.

## Extension points

The server fills the provider slots that need concrete, environment-dependent implementations:

| Slot | Registered | Rule |
|---|---|---|
| `IEInvoiceChannel` | `LocalOperatorChannel` with the demo company (`12345678`) and demo customers as its receivers | In Development unless `EInvoicing:UseLocalOperator=false` (#84), elsewhere only with `EInvoicing:UseLocalOperator=true` (which the AppHost sets). Otherwise none: the e-invoicing worker logs that no channel exists. |
| `ITaxFilingChannel` | `LocalEmtaFilingChannel` | In Development and Testing, or with `TaxFiling:UseLocalAuthority=true`. Otherwise none, so a filing is recorded as failed with `channel-unavailable`. |
| `IScheduledInput` for the rate import | `ExchangeRateImportInput` over `Distribution.ExchangeRateSources` | `ExchangeRates:Ecb:Url` set → `EcbExchangeRateSource` (daily feed plus `eurofxref-hist-90d.xml`, HTTP client with 30 s timeout and a size cap). Else in Development or with `ExchangeRates:UseFixed=true` → fixed local rates recorded with source `fixed`, never `ECB`. Else start-up fails. Checked at start-up, so a bad URL stops the server. |
| `IScheduledInput` | `RecurringJournalInput` | always |
| `IScheduledInput` | `ContractBillingInput` | always, registered with a kernel factory (the host's `IKernel`, resolved at the first pre-check); the billing date is the occurrence's date (C32), and a run over all contracts is pre-checked by simulation and `refused` filled (contracts §9) |
| `IScheduledInput` | `PlanningProposalsInput` | always; reads `planning.proposals` over a `ReadScope` of the occurrence's company (committed state, read models, history, the company's decision rules, today = the occurrence's date), planning P3 / PE40 |
| `IScheduledInput` | `FollowUpRecordInput` | always; fills `follow-up.record` with the day's signals over the same read scope as the planning input (sales-assistant decision 12, #582) |

Modules in hook order (`Distribution.Modules()`): Finance, Sales, CRM, SalesAssistant (#582), Purchasing, TaxReturns, Payments,
PurchasePayments, Projects, Bank, Ledger, Contracts, Documents, Reporting, Home, Inbox, EInvoicing, Scheduler,
FeatureFlags, Policy, ActivityLog, CustomFields, Extensions (#35), Inventory (#140), Orders (#139), Manufacturing (#150), Planning (#492), the EU localization, the Estonian localization, Identity, System.

**Clock (#406, [demo data spec](../../specs/demo-data.md) 2.3, DD27).** `ServerApp.Build(args, TimeProvider? timeProvider = null)`:
null keeps `TimeProvider.System`; a clock passed in code replaces the host's `TimeProvider` service, which the kernel
commits with. Only code can pass one (the demo data generator's embedded host); `ServerApp.RunAsync` has no parameter for
it and no configuration key changes the clock. The demo company seed now asks the host's `DemoDataAllowance` (the rule
`DemoData.Allowed` moved to Host) whether to seed.

### A server with modules of your own

Whoever runs New Day can build a server with trusted modules besides the shipped ones, without changing this repository
([e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md), decisions 35 and 36). They are compiled into the program; a
running server never loads code from a folder or a setting.

1. Take this repository at one commit into your own, for example as a git submodule.
2. Write the module: a class library that references the `NewDay.*` projects it needs, with a class that implements `IModule`,
   or `IHostedModule` when it also has services or routes.
3. Write the program: a `Microsoft.NET.Sdk.Web` project that references `NewDay.Server` and the module, with one line:

   ```csharp
   await NewDay.Server.ServerApp.RunAsync(args, [new MyModule()]);
   ```

4. Build its image as `src/NewDay.Server/Dockerfile` does, with your program as the entry point. It takes the same arguments
   (`migrate`, `check-new-projections`, `rebuild-projections`) and settings as ours. `infra/live/build-images.sh` builds it
   from your Dockerfile and context when `infra/.env` names them.

The additional modules come after the shipped ones, in the given order. They have the same hooks and pass the same checks at
start, and *System and modules* lists them with their version. `ServerApp.Build(args, timeProvider, additional)` builds the same
server without starting it, for tests. `migrate` never calls an additional module's `AddServices`, so the migration job does
not need the module's settings or secrets.

A module with commands of its own also needs a permission for them: a command that no scope covers is refused to everybody over
REST and MCP, and in a schedule. In `AddServices` the module extends the catalog that is **already registered** (not
`ScopeCatalog.Default`, or the scopes of another additional module are lost) and tells the token service the scope's name:

```csharp
// No catalog is registered when the server has no database.
if (services.LastOrDefault(d => d.ServiceType == typeof(ScopeCatalog))?.ImplementationInstance is ScopeCatalog catalog)
{
    services.Replace(ServiceDescriptor.Singleton(catalog.WithScopes([/* the module's scope and its command patterns */])));
    services.Configure<OpenIddictServerOptions>(o => o.Scopes.Add("my-module.write"));
}
```

`WithScopes` refuses reserved prefixes and patterns that overlap a shipped scope. The person also needs a role whose permission
set covers the commands: of the shipped roles only one with `*` does, so define a permission set and a role for the others.

**A module that connects an e-invoice channel names its environment** ([ADR 0066](../../adr/0066-connected-channel-names-its-environment.md)).
The Estonian pack describes the channel `ee-operator` as `local`, the environment of its stand-in. A module that connects a channel
to an operator's service implements `IEInvoiceProviderSource` and describes it again, with the same code and `test` or `live`:

```csharp
public sealed class MyOperatorModule : IHostedModule, IEInvoiceProviderSource
{
    private string? _environment;

    public string Name => "my-company.operator";

    public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

    public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

    // Empty until AddServices: `migrate` never calls it, and there the pack's description stands.
    public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => _environment is null
        ? []
        : [new("ee-operator", ["e-arve-1.2"], Sends: true, Receives: true) { Environment = _environment }];

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        _environment = context.Configuration["MyOperator:Environment"] // test or live
            ?? throw new InvalidOperationException("MyOperator:Environment is missing.");
        services.AddSingleton<IEInvoiceChannel>(new MyOperatorChannel(_environment)); // its Environment is the same
    }

    public void MapRoutes(IEndpointRouteBuilder routes) { }
}
```

The later description replaces the pack's, for handlers and workers. It must not change after `AddServices`. The server does not
start when the description and the connection name different environments, when a channel has two connections (the stand-in, on
in Development and with `EInvoicing:UseLocalOperator=true`, is one), or when one is `live` without `EInvoicing:AllowLive=true`.

**A server that must have a connection says so in `EInvoicing:RequiredChannels`** (decision 37): channel codes as one value,
separated by commas, for example `ee-operator`. Without it a server built or configured without the connection starts and only
logs that no channel is configured.

- **Give the setting to the server and to the migration job**, in the deployment's template. `migrate` reads only environment
  variables (`EInvoicing__RequiredChannels`) and the command line, not the settings files. A value set by hand on a running
  server is lost at the next deployment, and the check with it. The live template gives it to both from
  `NEWDAY_REQUIRED_CHANNELS` in the hoster's `infra/.env` (#819), and the module's other settings and secrets to the server
  ([infra/README.md](../../../infra/README.md), live, "A server with modules of your own"). dev's template does not.
- **`migrate`** refuses, before it contacts the database, when no module of the build names the code in
  `IEInvoiceChannelModule.ConnectsChannels`. So the module that connects the channel implements that interface too:

  ```csharp
  // Known without settings: `migrate` asks for it and never calls AddServices.
  public IReadOnlyList<string> ConnectsChannels => ["ee-operator"];
  ```

  This says that the build contains the connection, not that it is configured; the job needs no secret for it.
- **The server** refuses in `ServerApp.Build`, before any hosted service starts and without calling a channel, when a required
  code has no registered connection that counts. `local` never counts; with `EInvoicing:AllowLive=true` only `live` does,
  otherwise `test` too. The error names the setting, the missing codes and the environment of a connection that does not count.
- **A channel's connection is created while the server is built**, also without the setting (the log names it). So its factory
  and constructor must not depend on a hosted service that has started, and must do no I/O.
- **`check-new-projections` and `rebuild-projections` do not check the setting.** They run also in a build without the connection.
- **Left out or empty**, nothing is checked. A value without a code (`" , "`, or only spaces) and sub-keys
  (`EInvoicing:RequiredChannels:0`, what a list in a settings file becomes) stop both. Codes are compared exactly; one written
  twice counts once.
- **Every start logs** the required codes or `none`, and each connected channel with its environment (event 5714).

**A module that stores something ties the database to it.** The kernel refuses to read a stored event or command whose type no
installed module registers. Once such a module was used, every later server on that database must contain it. A module that
only connects something, such as an e-invoice channel, should therefore store no events of its own; it can then be added
and removed freely as far as the database goes. A company set up for a removed channel can no longer send or receive e-invoices,
and a start checks this only for the channels in `EInvoicing:RequiredChannels`.

## Workers and integrations

- **The workers of the modules** (costing, rendering, e-mail, sending e-invoices, filing tax returns and others) are
  registered by the modules, not here. Several servers may run on one database: nine of these workers then work on one server
  at a time, and on another when that one stops or its connection to the database is lost. Which ones they are, and how a
  server notices the loss, is in [Host](Host.md), *Subscriber leases* (#906).
- **`DemoCompanySeed`** (hosted service, once at start). Runs only where `Enabled` says: Development and Testing while
  `Identity:SeedDevTenant` is on (default on); Staging only with `Seed:DemoData=true`; never elsewhere. The demo
  parties, projects and treatments are skipped when `Seed:DemoData=false`. Retries 5 times with a growing delay (the
  database may still be starting), then logs and gives up without stopping the server. Log events 5701–5712.
- **`migrate` mode** (`ServerApp.RunAsync`): `NewDay.Server migrate` reads only environment variables and the command line,
  needs `ConnectionStrings:newday` as the owner role and, for the app role, `Database:AppRole` and
  `Secrets:db-app-password`. It waits up to about three minutes for the database (36 × 5 s, also on PostgreSQL
  `57P03`), runs `NewDayDatabase.MigrateAsync` (see [Host](Host.md)) and exits. A deployment runs it before the server,
  which then runs with `Database:MigrateOnStartup=false` (outside Development and Testing that server fails to start
  until the job has run, #666). The job also migrates the personal-data key store: `Migrate:KeysConnectionString` is
  the owner's connection to the key database (the server's `PersonalData:KeysConnectionString` is the app role's);
  empty means `{database}_keys` on the owner's server. First of all it checks `EInvoicing:RequiredChannels` against the build's
  modules (above, *A server with modules of your own*). It refuses, before changing anything, a key connection whose
  user is `Database:AppRole`, that names no user, or that names the tenant database itself. `Database:MaxTransactionCatchUp`
  (default 50 million; a whole number from 0 to one billion, anything else stops the job before it connects) limits how many
  empty transactions the kernel's migration may run to move the database server's transaction counter past the
  restored transaction ids after a restore onto another server (#430, see [Kernel](Kernel.md)); further behind, the job
  fails with `TransactionCounterBehindException` and changes nothing.
- **`check-new-projections` and `rebuild-projections` modes** (`ServerApp.RunAsync`, #826): like `migrate` they run instead of
  the server, before `ServerApp.Build`, so without a web host, workers or the token service's certificates, and read only
  environment variables and the command line. They use `Distribution.Modules()` and the program's additional modules, and sign in as the app role
  (`ConnectionStrings:newday`). The first says whether the first start of this version would build a projection or a list
  index on the database: exit code 0 no, 3 yes (with the names), anything else it cannot tell. The second builds all of
  them again from the books, and refuses to delete one that its version does not know. What they print and which other
  settings they read is in [Host](Host.md) (`ProjectionModes`). `infra/live/release.sh` asks the new image after its
  migration, and stops the old server before it starts the new one when the answer is 3, because what an old server
  commits after such a build is missing from it. It asks again once the new server answers; then nothing may be left, and
  after every release no old server may run any more. A person runs the rebuild, with the server stopped, when an old
  server did commit beside a new one, or when the first build takes longer than Azure waits for a server to answer
  ([infra/README.md](../../../infra/README.md), live, "New projections").
- **Docker** (`src/NewDay.Server/Dockerfile`, build context the repository root): .NET 10 SDK publish, then the
  `aspnet:10.0` runtime image as the non-root `app` user on port 8080. `dotnet NewDay.Server.dll migrate` runs the
  migrations from the same image, and the two projection modes run from it as well. Each module's agent skill is in the
  output as `skills/<project name>/skill.md`
  (#685): files that projects copy to the output must not share a path, or the publish fails, and an architecture
  test (`OutputFileCollisionTests`) checks the project files for it. Nothing reads the skills at run time yet.
  `/app/licenses/` holds `LICENSE`, `THIRD-PARTY-NOTICES.md`, `LICENSE-Roboto.txt` and `THIRD-PARTY-LICENSES.txt`
  (#658): the licence and notice files of every NuGet package that ships, written by `tools/third-party-notices.py`
  next to this project and checked in local CI with the notices.
- **Local run without Aspire**: `launchSettings.json` profile `http` on `http://localhost:5180`, Development.
  `appsettings.Development.json` turns on the fake Entra ID with two directories (Contoso: three users, one disabled;
  Fabrikam: two users, one with an unverified email) for trying Entra sign-in and invitations locally.
- **End-to-end host**: `ServerApp` is public so `tools/NewDay.E2EHost` runs exactly the shipped server on a throwaway
  database (used by `web` `npm run test:e2e:real`).

### AppHost (`src/NewDay.AppHost`)

The local development topology, started with `aspire run` or `dotnet run --project src/NewDay.AppHost` (Aspire SDK
13.6.5; DCP and the dashboard come from NuGet, so no Aspire CLI is needed). It needs only Docker:

| Resource | What |
|---|---|
| `postgres` | PostgreSQL 17 with the data volume `newday-postgres-data`; database `newday` (password in the AppHost's user secrets) |
| `gotenberg` | `gotenberg/gotenberg:8`, HTML to PDF/A, JavaScript off, Chromium may load only `file:///tmp/` |
| `mailpit` | `axllent/mailpit:v1`, SMTP 1025 without TLS, web UI 8025; catches every email |
| `server` | `NewDay.Server` with the database reference, `Gotenberg__Url`, `Email__Smtp__*` (security `None`), `Email__From=invoices@newday.test`, `EInvoicing__UseLocalOperator=true`; health check `/health` |
| `web` | the Vite app in `web/` on fixed port 5173 (the token service registers `http://localhost:5173/signin-callback`), referencing the server; `NEWDAY_MOCK=1` when `Web:UseMock=true` |

The dashboard runs on `http://localhost:15180`. No Azure resource is declared.

### ServiceDefaults (`src/NewDay.ServiceDefaults`)

`AddServiceDefaults()` (called first by `NewDayHost.CreateBuilder`): OpenTelemetry logs (formatted messages and
scopes), metrics (ASP.NET Core, HTTP client, runtime) and traces (ASP.NET Core without `/health` and `/alive`, HTTP
client), exported over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (the Aspire dashboard locally, any collector
elsewhere), and a `self` health check tagged `live`. `MapDefaultEndpoints()` maps `/health` (every check) and `/alive`
(only `live` checks). No cloud-specific code. It also registers one process-wide `Microsoft.AspNetCore`
`ActivitySource` instance, so a stopping host cannot dispose it while another host in the same process starts (#502).

## Invariants

- The server is the only product project that names business modules and country packs; the host and platform
  projects reference none (`ModuleHookArchitectureTests`, `CountryNeutralityTests`).
- Nothing needs Azure to start or test (`NoAzureDependencyTests`); the AppHost topology is checked by `AppHostTests` and
  `WebAppTopologyTests` in `NewDay.Host.Tests`.
- The checked-in contracts are generated from `Distribution.Modules()` (`ContractDriftTests` in `NewDay.Contracts.Tests`; regenerate with
  `NEWDAY_UPDATE_CONTRACTS=1 dotnet test tests/NewDay.Contracts.Tests`).

## Archived companies (#699)

[company-archive](../../specs/company-archive.md) CA44: `DemoCompanySeed` leaves an archived demo company alone: no year, pack, e-invoicing or demo data, and no
refusal in the log (one Information line, event 5713). `Distribution` adds `CompanyArchiveModule`, which surfaces the
two archive commands.

## Known limits and follow-ups

- No real e-invoice operator or tax authority channel is registered yet; outside development both are absent. A deployment is
  checked for one only when the hoster sets `NEWDAY_REQUIRED_CHANNELS` (live; dev's template does not have it).
- `check-new-projections` does not see a projection that a version removes, and neither going back a version nor the dev
  release asks it (#877).
- The demo seed is Estonian only (`EstonianDemoCompany`).
