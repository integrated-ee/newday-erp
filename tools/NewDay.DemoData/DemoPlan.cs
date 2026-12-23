using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>The stages of a business day (docs/specs/demo-data.md 2.5), and setup before Start.</summary>
public enum DemoStage
{
    /// <summary>Setup before Start (serial).</summary>
    Setup,

    /// <summary>Stage 1: lanes <c>people/1</c> … <c>people/4</c>.</summary>
    People,

    /// <summary>Stage 1b (Mondays): lane <c>approve</c>.</summary>
    Approvals,

    /// <summary>Stage 2: lanes <c>crm</c>, <c>sales</c>, <c>purchases</c>.</summary>
    Business,

    /// <summary>
    /// Stage 2b (D2, decision 36; serial): lane <c>stock</c>, every command that moves stock or writes an order, receipt,
    /// shipment, return or stock document, and every invoice and credit memo matched to their lines.
    /// </summary>
    Stock,

    /// <summary>Stage 3: lane <c>bank</c>.</summary>
    Bank,

    /// <summary>Stage 4: lane <c>close</c> (serial).</summary>
    Close,
}

/// <summary>The three actors of docs/specs/demo-data.md 1.4.</summary>
public enum DemoActorRole
{
    /// <summary>The owner, a person with the Admin role (<c>admin@dev</c>).</summary>
    Owner,

    /// <summary>The accountant, a person with the Accountant role (<c>accountant@dev</c>).</summary>
    Accountant,

    /// <summary>The bookkeeping agent <c>newday-demo-data</c>, on behalf of the accountant.</summary>
    Agent,
}

/// <summary>One plan as the engine decided it. Every target receives the same plans.</summary>
/// <param name="Key">The plan key, unique in the run; the report and errors name plans by it.</param>
/// <param name="Lane">The lane, e.g. <c>people/2</c>, <c>bank</c>, <c>close</c>.</param>
/// <param name="Stage">The stage.</param>
/// <param name="BusinessDate">The business day the plan belongs to.</param>
/// <param name="Actor">The actor of every step.</param>
/// <param name="Plan">The kernel plan: plan id and commands (all ids from <see cref="DemoIds"/>).</param>
/// <param name="Provenance">The reason and the one <c>demo</c> source.</param>
/// <param name="Context">The context an in-process target sends it with (tenant, company, actor, on behalf of, provenance, signed-in time); null on <c>api</c>.</param>
public sealed record DemoPlan(
    string Key,
    string Lane,
    DemoStage Stage,
    DateOnly BusinessDate,
    DemoActorRole Actor,
    CommandPlan Plan,
    Provenance Provenance,
    CommandContext? Context)
{
    /// <summary>The module that planned it, as <c>code@version</c>, e.g. <c>projects@1</c>.</summary>
    public string Module { get; init; } = string.Empty;

    /// <summary>The planning module's own actor entries (commands the table of 1.4 does not list); null for none.</summary>
    internal IReadOnlyDictionary<string, DemoActorRole>? ModuleActors { get; init; }
}

/// <summary>Sends a plan to the target in a mode and returns the kernel's result.</summary>
/// <param name="plan">The plan.</param>
/// <param name="mode">Simulate (with <c>--check-simulate</c>, before the execution) or execute.</param>
/// <param name="cancellationToken">Cancels the call.</param>
public delegate Task<ExecutionResult> DemoPlanSender(DemoPlan plan, ExecutionMode mode, CancellationToken cancellationToken);

/// <summary>
/// A test seam around every send to the target (simulations included): it may observe the plan and the result, change
/// the plan, or answer itself. It must call <paramref name="next"/> to reach the target.
/// </summary>
/// <param name="plan">The plan the engine sends.</param>
/// <param name="mode">The mode.</param>
/// <param name="next">The target.</param>
/// <param name="cancellationToken">Cancels the call.</param>
public delegate Task<ExecutionResult> DemoPlanInterceptor(DemoPlan plan, ExecutionMode mode, DemoPlanSender next, CancellationToken cancellationToken);

/// <summary>What a run gets from outside the options.</summary>
public sealed record DemoRunSettings
{
    /// <summary>The clock of the system date (the default Today and the <c>demo.today-in-future</c> check): the date of its local time.</summary>
    public TimeProvider SystemClock { get; init; } = TimeProvider.System;

    /// <summary>An interceptor around every send; null for none.</summary>
    public DemoPlanInterceptor? Intercept { get; init; }

    /// <summary>
    /// Test seam (DD11): reorders the plans of each wave (the plans the engine sends together, one per lane of a parallel
    /// stage) before they are sent. It returns the same plans in another order; null keeps the engine's order.
    /// </summary>
    public Func<IReadOnlyList<DemoPlan>, IReadOnlyList<DemoPlan>>? PermuteWave { get; init; }

    /// <summary>
    /// The caller's environment: <c>DOTNET_ENVIRONMENT</c> / <c>ASPNETCORE_ENVIRONMENT</c> (the guard of 1.3),
    /// <c>NEWDAY_TOKEN</c>, <c>NEWDAY_ACCOUNTANT_TOKEN</c>, <c>NEWDAY_AGENT_TOKEN</c> (api) and
    /// <c>NEWDAY_CONNECTION_STRING</c> (local). Tests pass their own; the tool reads the process's.
    /// </summary>
    public Func<string, string?> EnvironmentVariables { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>The scenarios and modules (docs/specs/demo-data.md 4.2).</summary>
    public DemoCatalog Catalog { get; init; } = DemoCatalog.Default;

    /// <summary>
    /// Test seam (DD120): called with the <c>asOf</c> day of every <c>planning.proposals</c> read the run makes (4b.6), on
    /// every target, before the read is sent; a stored set found instead (2.6, DME29) is not a read. Null for none. It may
    /// be called from several lanes at once.
    /// </summary>
    public Action<DateOnly>? OnPlanningRead { get; init; }

    /// <summary>
    /// Test seam (#916): called with the streams of every read of the database that V5 makes on <c>local</c>, before it is
    /// made, as <c>{category}/{key}</c> in stream order: a page of up to 1,000 rebuilt streams, or one stream when a page
    /// is compared again one at a time. Null for none. It may be called from several lanes at once.
    /// </summary>
    public Action<IReadOnlyList<string>>? OnReplayRead { get; init; }
}
