# Public surface the demo data D1 part 1 tests assume

Written by the test author from `docs/specs/demo-data.md` and ADR 0035 (#406), before any implementation. The stubs in
`tools/NewDay.DemoData` have exactly these members, each throwing `NotImplementedException`; build against them.
Anything not listed is the implementer's choice (keep it `internal`). Namespace `NewDay.DemoData`.

## Project

`tools/NewDay.DemoData/NewDay.DemoData.csproj`: console application (`AssemblyName` `newday-demo`) and the library the
tests reference. It references `NewDay.Server` and `NewDay.Kernel.Testing`. No new package (spec section 11).

## Ids (2.1)

```csharp
public sealed record DemoIdScope(long Seed, string CompanyName, string Scenario, DateOnly Today, string Module);
    // Scenario and Module are "code@version", e.g. "projects-company@1", "projects@1".
public static class DemoIds
{
    public static Guid Namespace { get; }                     // fixed once, never changed
    public static Guid For(DemoIdScope run, string key);       // v5 of "{seed}\n{companyName}\n{scenario}\n{today:yyyy-MM-dd}\n{module}\n{key}"
    public static Guid Company(string companyName);            // v5 of "company\n{companyName}"
}
```

The name is UTF-8, the seed invariant decimal (`-12` keeps its sign). Version 5 per RFC 9562: SHA-1 over the
namespace's bytes in network order followed by the name.

## Random streams (2.2)

```csharp
public sealed class DemoRandom
{
    public static DemoRandom For(long seed, string stream);    // state = first 8 bytes LE of SHA-256(UTF-8 "{seed}\n{stream}")
    public ulong NextUInt64();
    public long NextInt(long n);                               // n ≥ 1, else ArgumentOutOfRangeException; always ≥ 1 draw
    public long NextInt(long min, long max);                   // max > min, else ArgumentOutOfRangeException
    public int Choose(params ReadOnlySpan<int> weights);       // empty, negative or zero total → ArgumentException
    public void Shuffle<T>(IList<T> list);
}
```

`n` is a `long`, so the spec's upper bound 2^63 is reachable only as `long.MaxValue` (2^63 − 1).

## Demo clock (2.3)

```csharp
public sealed class DemoClock : TimeProvider
{
    public IDisposable Set(DateTimeOffset instant);            // per async flow (AsyncLocal); scopes nest
    public override DateTimeOffset GetUtcNow();                // InvalidOperationException when unset (DD26)
}
```

Instants the tests expect (Europe/Tallinn): people 09:00, approvals 09:30, CRM/sales/purchases 11:00, bank 15:00 on the
plan's business date; the close stage 17:00 + one minute per close plan of that day, in engine order; setup 08:00 on
the day before Start + one minute per setup plan.

## Options and command line (8)

```csharp
public enum DemoTargetKind { Local, Api, Memory }
public enum DemoScale { Small, Standard }
public enum DemoVerb { Generate, Verify, Scenarios }

public sealed record DemoOptions
{
    public required DemoTargetKind Target { get; init; }
    public string Scenario { get; init; } = "projects-company@1";
    public long Seed { get; init; } = 1;
    public string CompanyName { get; init; } = "Põhjatäht Konsultatsioonid OÜ";
    public DateOnly? Today { get; init; }                      // null = the system date
    public int Months { get; init; } = 24;
    public DemoScale Scale { get; init; } = DemoScale.Small;   // Standard in part 2
    public int Parallel { get; init; } = 4;
    public IReadOnlyList<string> Modules { get; init; } = [];
    public string? ConnectionString { get; init; }
    public Uri? Url { get; init; }
    public bool CheckSimulate { get; init; }
    public string? ReportPath { get; init; }
}

public sealed record DemoParsed(DemoVerb? Verb, DemoOptions? Options, TypedError? Error);
public static class DemoCommandLine
{
    public static DemoParsed Parse(IReadOnlyList<string> args);   // "generate|verify|scenarios" then options
    public static Task<int> MainAsync(string[] args);
}
```

Errors are `NewDay.Kernel.TypedError` with `Field` = the option as written (`--company-name`) and `Rule` as in
section 8: `demo.option-required` (missing `--target`), `demo.invalid-option` (`date` for `--today` not `yyyy-MM-dd` or
not a date, `integer` for `--seed`/`--months`/`--parallel`, `range` for months outside 3–120 and parallel outside
1–16, `one-of` for `--target`/`--scale`, `absolute-url` for a `--url` that is not an absolute `http(s)` URL,
`plain-text` for a company name with a control character (`char.IsControl`), longer than 100 characters, or empty),
`demo.unknown-option` (field the unknown option; `--token` is one), `demo.duplicate-option`. Part 1 also refuses (review ruling): `--scale standard` and a non-empty `--modules` with `demo.invalid-option`
(fields `--scale`, `--modules`, rule `not-yet-available`), in `Parse` and in `GenerateAsync` (nothing sent); and
`verify --target memory` with `demo.invalid-option` (field `--target`, rule `memory-needs-generate`), because a fresh
in-memory kernel holds nothing to verify. **The default scale is `small`** until part 2 (`DemoOptions.Scale`). `--scenario projects-company`
means the latest version. `--modules` is comma-separated.

## Plans, actors and the test seam (1.2, 1.4, 2.5)

```csharp
public enum DemoStage { Setup, People, Approvals, Business, Bank, Close }   // Business = stage 2 (crm, sales, purchases)
public enum DemoActorRole { Owner, Accountant, Agent }

public sealed record DemoPlan(string Key, string Lane, DemoStage Stage, DateOnly BusinessDate, DemoActorRole Actor,
    CommandPlan Plan, Provenance Provenance, CommandContext? Context);

public delegate Task<ExecutionResult> DemoPlanSender(DemoPlan plan, ExecutionMode mode, CancellationToken cancellationToken);
public delegate Task<ExecutionResult> DemoPlanInterceptor(DemoPlan plan, ExecutionMode mode, DemoPlanSender next, CancellationToken cancellationToken);

public sealed record DemoRunSettings
{
    public TimeProvider SystemClock { get; init; } = TimeProvider.System;   // the system date = date of its local time
    public DemoPlanInterceptor? Intercept { get; init; }
    public Func<IReadOnlyList<DemoPlan>, IReadOnlyList<DemoPlan>>? PermuteWave { get; init; }   // DD11 seam
}

public static class DemoActors
{
    public static Guid AgentId { get; }      // becomes DevTenant.DemoDataAgentId in part 2
    public static Actor Owner { get; }       // new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person)
    public static Actor Accountant { get; }  // new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person)
    public static Actor Agent { get; }       // new Actor(AgentId.ToString("D"), ActorKind.Agent), on behalf of Accountant
}

public static class DemoNameLists
{
    public static IReadOnlySet<string> FirstNames { get; }   // from tools/NewDay.DemoData/Data/
    public static IReadOnlySet<string> Surnames { get; }
}
```

- One plan has one actor; `Context` is what the in-process target sends (tenant `DevTenant.TenantId`, the company,
  the actor, `OnBehalfOf` = `DemoActors.Accountant` for the agent, the plan's `Provenance` with `Vouched = true`, the
  fabricated `SignedInAt`).
- Lane names: `people/1` … `people/4`, `approve`, `crm`, `sales`, `purchases`, `bank`, `close`; setup's lane name is
  free. `Key` is unique in the run and stable across reruns.
- **The interceptor** wraps every send to the target, simulations included: with `CheckSimulate` the engine sends each
  plan with `ExecutionMode.Simulate`, compares, then with `ExecutionMode.Execute`. The tests use it to observe, to
  cancel after a plan, to refuse a plan (DD23) and to alter a simulation result (DD17). It is called concurrently
  from parallel lanes. A simulation result that differs from its execution's (events, journal entries, numbers) must
  stop the run (`Failed`) before that plan executes.
- **`PermuteWave`** (review ruling, DD11): before a wave is sent, the engine passes its plans (one per lane of a
  parallel stage, in engine order) to the function and sends them in the order it returns (the same plans). It is
  called from the engine's thread per wave. DD11 runs `--parallel 8` with a seeded shuffle and with a reversal of each
  wave and expects the fingerprints of `--parallel 1`, and that at least one wave of two or more plans was reordered.
- The access check of 1.2 runs in process; on `memory` the target knows the dev seed's identity.

## Targets and the engine (1.2, 2.6, 7)

```csharp
public abstract class DemoTarget { public abstract DemoTargetKind Kind { get; } }   // implementations live in this assembly
public sealed class MemoryTarget : DemoTarget
{
    public MemoryTarget();
    public InMemoryKernel Kernel { get; }     // Distribution.Modules(), time = Clock
    public DemoClock Clock { get; }
    public TenantId Tenant { get; }           // DevTenant.TenantId
}

public static class DemoGenerator
{
    public static Task<DemoRunReport> GenerateAsync(DemoOptions options, DemoTarget target, DemoRunSettings? settings = null, CancellationToken cancellationToken = default);
    public static Task<DemoVerifyReport> VerifyAsync(DemoOptions options, DemoTarget target, DemoRunSettings? settings = null, CancellationToken cancellationToken = default);
}
```

- `GenerateAsync` never throws for a refusal, a failure or a cancellation; the report says which. A run refused
  before the first plan (options, guard, manifest) sends nothing and leaves the kernel untouched (log, journal, audit,
  record versions). Cancellation (checked before every plan) ends `Cancelled`.
- One `MemoryTarget` is one database: a second `GenerateAsync` on it is a rerun (DD20–DD23). The kernel's
  `CommittedAt` comes from `Clock`; a test that executes a command by hand sets `Clock` first.
- `GenerateAsync` runs `verify` after a complete run and puts it in `DemoRunReport.Verification`.

## Report and verify (2.6, 6, 7)

```csharp
public enum DemoRunStatus { Complete, Failed, Cancelled }
public sealed record DemoFingerprints(string Plan, string Ledger, string? State);   // lowercase hex SHA-256 (64 chars)
public sealed record DemoLaneReport(string Lane, string? LastCommittedPlan, int Plans);
public sealed record DemoTiming(string Name, TimeSpan Elapsed);
public sealed record DemoPlanTiming(string PlanKey, TimeSpan Elapsed);
public sealed record DemoTimings(TimeSpan Total, IReadOnlyList<DemoTiming> Lanes, IReadOnlyList<DemoTiming> Stages,
    double PlansPerSecond, double StepsPerSecond, IReadOnlyList<DemoPlanTiming> SlowestPlans);
public sealed record DemoCheckResult(string Id, bool Passed, IReadOnlyList<string> Findings);
public sealed record DemoVerifyReport(IReadOnlyList<DemoCheckResult> Checks) { public bool Passed { get; } }

public sealed record DemoRunReport
{
    required DemoRunStatus Status; TypedError? Error; required string Scenario; long Seed; required string CompanyName;
    CompanyId Company; DateOnly Today; DateOnly Start; int Months; DemoScale Scale; DemoTargetKind Target; int Parallel;
    DemoFingerprints? Fingerprints;                 // null when nothing was sent
    int PlansSent; int PlansCommitted; int PlansDuplicate; int Steps;
    IReadOnlyList<DemoLaneReport> Lanes;
    IReadOnlyList<Guid> RecentBankEntries; IReadOnlyList<Guid> UnidentifiedBankEntries;
    IReadOnlyList<string> Substitutions; IReadOnlyList<Guid> PendingVendorBankAccounts;
    DemoVerifyReport? Verification;
    DemoTimings? Timings;
    public string ToJson();
}
```

- `PlansSent` counts executions (duplicates included, simulations not); `Steps` the commands of those plans;
  `PlansCommitted` the new commits; `PlansDuplicate` the duplicates.
- `ToJson()` is the `--report` file: every time-dependent value under the top-level `timings` and nowhere else, so two
  equal runs give equal JSON once `timings` is removed (DD10).
- `Timings.Lanes` names exactly the lanes of `Lanes`; `SlowestPlans` has 10 entries (the small run has more than 10
  plans), slowest first, keyed by plan key.
- Check ids: `V1` … `V10`, `key-figures` (DD43), `smoke` (DD44); all twelve on `memory`. A failed check has findings.

## Error codes the tests read

`demo.invalid-option`, `demo.option-required`, `demo.unknown-option`, `demo.duplicate-option`, `demo.today-in-future`
(field `--today`), `demo.options-changed` (args: one or more keys starting with the option name, e.g. `today.old`,
`today.new`, whose values hold the old and new values; `manifest…` with "none" for a company without a manifest),
`demo.command-refused` (args `lane`, `planKey`, and the kernel's errors somewhere in the args, e.g. their codes),
`demo.lane-overlap`.

## Contract members the tests read (existing contracts, by JSON name)

From the committed events: `project-entry.time-recorded`, `.approved`, `.reversed`, `.expense-recorded`;
`project.invoiced`; `sales.invoice-posted`, `.credit-memo-posted`, `.quote-accepted`, `-declined`, `-expired`;
`contract.period-invoiced`; `purchase.invoice-posted`; `crm.opportunity-created`, `-won`, `-lost`;
`bank.statement-imported`, `bank.entry-imported`, `-matched`, `-unmatched`, `-posted-to-account`,
`-posting-reversed`; `payments.item-settled`, `payments.settlement-applied`; `ledger.journal-posted` (`description`
"Payroll …" for payroll journals, `recurringCode` "DEPR"), `ledger.journal-reversed`; `vat.return-filed`,
`vat.return-amended`; `period.closed`, `period.reopened`; `account.created`; `schedule.run-recorded`. The internal
project's code is `INTERNAL`; the internal customer's name is "{company} sisetööd".

# D1 part 2: proposed public surface (test author, before implementation)

Proposed by the test author from `docs/specs/demo-data.md` (sections 1.2–1.6, 2.3, 4.2, 8, 10) and ADR 0035. The part 2
tests compile against exactly these declarations; anything not listed stays the implementer's choice (keep it
`internal`). Where the implementer's step 1 (b7843e2) already declared a member, the signature below extends it
compatibly. **Proposed** means: build to it, or say in the PR why not, and the tests are changed with a ruling.

## Options (8)

- `DemoOptions.Scale` defaults to `DemoScale.Standard`; `--scale standard` and `--modules a@1,b@2` parse (no
  `not-yet-available`). `--modules` keeps the order given.
- `GenerateAsync` still never throws: a connection that cannot be opened on `local` is a `Failed` report with an
  error, not an exception (the loopback tests of `LocalGuardTests` rely on it).

## Settings (test seams)

```csharp
public sealed record DemoRunSettings
{
    // part 1 members unchanged
    public Func<string, string?> EnvironmentVariables { get; init; } = Environment.GetEnvironmentVariable;
        // the caller's environment: DOTNET_ENVIRONMENT / ASPNETCORE_ENVIRONMENT (guard 1.3), NEWDAY_TOKEN,
        // NEWDAY_ACCOUNTANT_TOKEN, NEWDAY_AGENT_TOKEN (api), NEWDAY_CONNECTION_STRING (local). Tests never touch the process's.
    public DemoCatalog Catalog { get; init; } = DemoCatalog.Default;   // scenarios and modules (4.2)
}
```

`SystemClock` is also the clock the engine judges an api token's sign-in freshness with: a step whose command needs a
recent sign-in (`[RequiresRecentSignIn]`) and whose actor's token `auth_time` is more than 15 minutes before
`SystemClock.GetUtcNow()` stops the run before that plan with `demo.sign-in-required` (args `actor`, `planKey`) (DD77).

## Targets (1.2)

```csharp
public sealed class LocalTarget : DemoTarget, IAsyncDisposable
{
    public LocalTarget(string connectionString, IReadOnlyList<string>? hostArguments = null);
        // hostArguments: extra "--key=value" configuration for the embedded host, as the server has it
        // (the tests pass --PersonalData:ErasureLogDirectory=…, the directory the server they seeded with used).
    public override DemoTargetKind Kind => DemoTargetKind.Local;
    public DemoClock Clock { get; }
    public ValueTask DisposeAsync();
}

public sealed class ApiTarget : DemoTarget, IDisposable
{
    public ApiTarget(Uri url, HttpMessageHandler? handler = null);
        // handler: the HTTP stack under the target's HttpClient (tests: a TestServer handler, a recording or faulty proxy);
        // null = a plain SocketsHttpHandler. Not disposed by the target.
    public override DemoTargetKind Kind => DemoTargetKind.Api;
    public Uri Url { get; }
    public void Dispose();
}
```

- The guard checks the target's own `ConnectionString` / `Url` (the options' copies are for the command line).
- The guard refusals of 1.3 come before any connection (local) or any request (api, except `GET /system/modules`
  for `server-refuses`): DD1 asserts no connection within 10 s, DD4 asserts zero requests.
- Arg formats the tests read: `demo.production-refused` rule `dev-tenant-only` arg `tenants` = the tenant slugs sorted
  ordinally, joined with `", "` (`"acme, dev"`); `demo.real-company-present` arg `company` holds the company's id (`D`
  format) or its name; `demo.server-running` arg `leases` names the leases (e.g. `documents.render`);
  `demo.not-permitted` args `actor` (the principal id or its role name) and `commands` (the missing command names);
  `demo.sign-in-required` args `actor`, `planKey`.
- Over api, the report's `Fingerprints.State` is null; plan and ledger are equal to local's and memory's (DD15).
- Transient failures (connection lost, 502/503/504) are retried with the same plan id, up to 5 times, backoff from 1 s.

## The plug-in API (4.2; see SCENARIOS.md "Choices")

```csharp
public interface IDemoModule
{
    string Code { get; }                                        // "toy-coffee"
    int Version { get; }                                        // 1
    IReadOnlyList<string> DependsOn { get; }                    // "projects@1"
    IReadOnlyList<string> Lanes { get; }                        // the lanes it plans into
    IReadOnlyDictionary<string, DemoActorRole> Actors { get; }  // actors of commands the 1.4 table does not list
    void Setup(DemoModuleContext context);                      // called once, after the modules it depends on
    void PlanDay(DemoModuleContext context, DateOnly day);      // every calendar day Start..Today, in dependency order
}

public interface IDemoScenario
{
    string Code { get; }                                        // "projects-company"
    int Version { get; }                                        // 1
    IReadOnlyList<string> Modules { get; }                      // "company@1", "parties@1", …
}

public sealed record DemoParty(Guid Id, string Name);

public sealed class DemoWorld                                   // the facts modules publish (read side for add-ons)
{
    public IReadOnlyList<DemoParty> Customers { get; }          // every customer created so far (internal one included)
    public IReadOnlyList<DemoParty> Vendors { get; }
    public bool IsWorkingDay(DateOnly day);                     // the scenario's calendar (pack holidays)
}

public sealed class DemoModuleContext                           // built by the engine, one per module
{
    public string Module { get; }                               // "toy-coffee@1"
    public long Seed { get; }
    public DateOnly Start { get; }
    public DateOnly Today { get; }
    public DemoWorld World { get; }
    public Guid Id(string key);                                 // DemoIds.For(run scope with this module, key)
    public DemoRandom Random(string stream);                    // DemoRandom.For(seed, "{code}/{stream}")
    public void Plan(string key, string lane, DemoStage stage, DemoActorRole actor, string activity, string reason, IReadOnlyList<Command> commands);
        // queues a plan for the current day (Setup: the setup stage); the engine builds the DemoPlan, its provenance
        // (source "{scenario}@{version}/{activity}" — for an add-on the activity names the module, e.g. "toy-coffee/setup"),
        // the plan id and the context; checks the actor (demo.actor-not-allowed, field the command) before sending.
}

public sealed class DemoCatalog
{
    public static DemoCatalog Default { get; }                  // projects-company@1 and its nine building blocks
    public IReadOnlyList<IDemoModule> Modules { get; }
    public IReadOnlyList<IDemoScenario> Scenarios { get; }
    public DemoCatalog With(IDemoModule module);                // a new catalog; registering is not validating
    public DemoCatalog With(IDemoScenario scenario);
    public IDemoScenario Scenario(string codeAtVersion);       // "projects-company@1"
}

public sealed record DemoPlan(/* part 1 members */)
{
    public string Module { get; init; }                         // "projects@1": the module that planned it
}
```

- The module set of a run = the scenario's modules + `--modules`, resolved against `Catalog` before the first plan:
  `demo.unknown-dependency` (field the module `code@version`, arg `dependency`), `demo.dependency-cycle` (field one
  module of the cycle), `demo.duplicate-module` (field the code; two modules of one code, in the scenario and the
  add-ons together). Nothing is sent.
- A module's `Actors` may only add commands the table of 1.4 does not list; a listed command keeps its table actor
  (`demo.actor-not-allowed` otherwise).
- The manifest names the add-ons (`&modules=…`), and the scenario version (`scenario.old` / `scenario.new` in
  `demo.options-changed`).

## Product changes (Host, Server, Kernel; section 10)

```csharp
namespace NewDay.Host;
public static class DemoData
{
    public static bool Allowed(IHostEnvironment environment, IConfiguration configuration);
        // Development and Testing unless Identity:SeedDevTenant=false; Staging only with Seed:DemoData=true; never elsewhere.
}
public sealed record DemoDataAllowance(bool Allowed);
    // registered as a singleton by NewDayHost.CreateBuilder from DemoData.Allowed; the seed, GET /system/modules and the
    // gateway read this one service, so a test may replace it (AddSingleton after the host's) to get a host that refuses.

namespace NewDay.Host.Identity;
public static class DevTenant
{
    public static readonly Guid DemoDataAgentId;                // fixed, a version 4 id like McpAgentId's
    public const string DemoDataClientId = "newday-demo-data";
}

namespace NewDay.Server;
public static class ServerApp
{
    public static WebApplication Build(string[] args, TimeProvider? timeProvider = null);
        // null = TimeProvider.System; the TimeProvider service of the built app is the one the kernel commits with.
}
```

- `GET /system/modules` answers a top-level boolean `demoDataAllowed` (JSON name; the record member is the
  implementer's choice, generated contracts regenerated).
- The `demo` source kind: id at most 200 characters (longer is refused, nothing commits); exempt from the existence
  check; allowed on tenant-level plans. With `DemoDataAllowance.Allowed == false` every request carrying one is
  refused 403 `demo.not-allowed` before scope, access and provenance checks, on `POST /commands/{name}`,
  `/commands/{name}/simulate`, `/plans`, `/simulate` and MCP tools (an error result, or a protocol error, naming the code).
- The client `newday-demo-data`: a public client signed in like `newday-mcp` (code + PKCE S256 on a loopback redirect of
  any port, consent page on first sign-in by `accountant@dev`); the token's subject is `DemoDataAgentId`. Its
  principal's `Commands` are the agent's list of 1.4 (with `crm.*`). Seeded in Development and Testing only. Its client
  display name is `newday-demo-data`, which is what `GET /principals/{id}` answers as `name`.

# D2: proposed public surface (test author, #583, before implementation)

Proposed by the test author from `docs/specs/demo-data.md` sections 1.2–1.4, 2.3, 2.5, 2.6, 4, 8 and 14 (D2). The D2 tests
compile against the existing surface; the one new member they need is looked up by name, so they build today and fail at
run time until it exists. **Proposed** as for part 2: build to it, or say in the PR why not.

## Stage 2b

```csharp
public enum DemoStage { Setup, People, Approvals, Business, Stock, Bank, Close }   // Stock = stage 2b, lane "stock" (2.5)
```

- The tests read it as `Enum.Parse<DemoStage>("Stock")` (`Trading.StockStage`); every stock-stage plan has
  `Lane == "stock"`, `Stage == Stock`, `Module == "trading@1"`. Add-ons may plan into it with lane `stock` (DD92 and the
  360-plan guard use this).
- The costing pass is not a lane and has no `DemoPlan`; its commands are the workers' (actor `inventory.costing`,
  `CostingWorker.Actor`), visible only in the kernel's audit.

## Catalog, options and the `scenarios` verb

- `DemoCatalog.Default` also holds `trading-company@1` = `company@1, parties@1, people@2, trading@1, bank@1, payroll@1,
  month-end@1` and the module `trading@1` (its `Lanes` include `stock`). `projects-company@2` stays the default scenario.
- `DemoCommandLine.Parse` without `--company-name` gives the scenario's default name (`trading-company@1` and
  `trading-company` → "Tähesaju Kontorikaup OÜ"; `projects-company@*` → "Põhjatäht Konsultatsioonid OÜ").
- `scenarios` prints one line per scenario starting `{code}@{version}`, naming its modules and its scales
  (`small`, `standard`).
- The manifest source of `company.create` (`{scenario}@{version}/setup?manifest&…`) names the scenario
  `trading-company@1` and no module (DD97, erratum E10, DTE3).

## Error args the tests read (section 14)

- `demo.insufficient-stock`: args `item`, `location`, `bin`, `lot` (present; empty string when null), `requested`,
  `available` (invariant decimals).
- `demo.plan-too-large`, rule `max-stock-plans-a-day`: args `day` (`yyyy-MM-dd`), `plans` (an integer above 360).
- These formats are pinned by erratum DTE14.
- `demo.costing-timeout`: arg `pending` holds the first ten item numbers and locations (or orders) with their blocker code
  (e.g. `cost.pending`).

## Clock (2.3)

Stock plans of a day commit at 13:00 Tallinn + 10 s × their index in the day; the costing pass after a stock stage at
14:00; the pass after setup one minute after setup's last plan. On `memory` the audit's `CommittedAt` shows it.
