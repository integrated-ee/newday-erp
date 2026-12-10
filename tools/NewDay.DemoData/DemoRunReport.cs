using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>How a run ended.</summary>
public enum DemoRunStatus
{
    /// <summary>Every plan committed (or was a duplicate).</summary>
    Complete,

    /// <summary>Refused before the first plan, or stopped by an error; see <see cref="DemoRunReport.Error"/>.</summary>
    Failed,

    /// <summary>Cancelled; every committed plan stays committed.</summary>
    Cancelled,
}

/// <summary>The fingerprints of docs/specs/demo-data.md 2.6: lowercase hex SHA-256.</summary>
/// <param name="Plan">Over every plan in engine order.</param>
/// <param name="Ledger">Over every journal entry of the company, sorted.</param>
/// <param name="State">Over every stream of the company with sealed values opened; null on <c>api</c>.</param>
public sealed record DemoFingerprints(string Plan, string Ledger, string? State);

/// <summary>One lane's progress.</summary>
/// <param name="Lane">The lane.</param>
/// <param name="LastCommittedPlan">The key of the lane's last committed plan (a duplicate counts); null when none.</param>
/// <param name="Plans">The plans of the lane sent in this run.</param>
public sealed record DemoLaneReport(string Lane, string? LastCommittedPlan, int Plans);

/// <summary>An elapsed time by name (a lane or a stage).</summary>
/// <param name="Name">The lane or stage.</param>
/// <param name="Elapsed">The time.</param>
public sealed record DemoTiming(string Name, TimeSpan Elapsed);

/// <summary>One plan's time.</summary>
/// <param name="PlanKey">The plan key.</param>
/// <param name="Elapsed">The time.</param>
public sealed record DemoPlanTiming(string PlanKey, TimeSpan Elapsed);

/// <summary>Every time-dependent part of the report (docs/specs/demo-data.md 6), and nothing else.</summary>
/// <param name="Total">The whole run, setup included.</param>
/// <param name="Lanes">Per lane.</param>
/// <param name="Stages">Per stage.</param>
/// <param name="PlansPerSecond">Plans sent per second.</param>
/// <param name="StepsPerSecond">Steps sent per second.</param>
/// <param name="SlowestPlans">The slowest 10 plans, slowest first.</param>
public sealed record DemoTimings(
    TimeSpan Total,
    IReadOnlyList<DemoTiming> Lanes,
    IReadOnlyList<DemoTiming> Stages,
    double PlansPerSecond,
    double StepsPerSecond,
    IReadOnlyList<DemoPlanTiming> SlowestPlans);

/// <summary>One check of <c>verify</c>.</summary>
/// <param name="Id"><c>V1</c> … <c>V10</c>, <c>key-figures</c> (DD43) or <c>smoke</c> (DD44).</param>
/// <param name="Passed">True when it holds.</param>
/// <param name="Findings">What does not hold; empty when passed.</param>
public sealed record DemoCheckResult(string Id, bool Passed, IReadOnlyList<string> Findings)
{
    /// <summary><c>passed</c> or <c>failed</c>.</summary>
    public string Status => Passed ? "passed" : "failed";
}

/// <summary>The result of <c>verify</c> (docs/specs/demo-data.md 7).</summary>
/// <param name="Checks">Every check that applies to the target, V5 only on <c>local</c> and <c>memory</c>.</param>
public sealed record DemoVerifyReport(IReadOnlyList<DemoCheckResult> Checks)
{
    /// <summary>True when every check passed.</summary>
    public bool Passed => Checks.Count > 0 && Checks.All(c => c.Passed);
}

/// <summary>The run report (docs/specs/demo-data.md 2.6, 6, 7; <c>--report</c>).</summary>
public sealed record DemoRunReport
{
    /// <summary>How the run ended.</summary>
    public required DemoRunStatus Status { get; init; }

    /// <summary>The refusal or failure (<c>demo.*</c>); null when complete or cancelled.</summary>
    public TypedError? Error { get; init; }

    /// <summary>The scenario as <c>code@version</c>.</summary>
    public required string Scenario { get; init; }

    /// <summary>The seed.</summary>
    public long Seed { get; init; }

    /// <summary>The company name.</summary>
    public required string CompanyName { get; init; }

    /// <summary>The company id (<see cref="DemoIds.Company"/>).</summary>
    public CompanyId Company { get; init; }

    /// <summary>Today, as resolved.</summary>
    public DateOnly Today { get; init; }

    /// <summary>Start (docs/specs/demo-data.md 2.4).</summary>
    public DateOnly Start { get; init; }

    /// <summary>The months.</summary>
    public int Months { get; init; }

    /// <summary>The scale.</summary>
    public DemoScale Scale { get; init; }

    /// <summary>The target.</summary>
    public DemoTargetKind Target { get; init; }

    /// <summary>The parallelism.</summary>
    public int Parallel { get; init; }

    /// <summary>The fingerprints; null when nothing was sent.</summary>
    public DemoFingerprints? Fingerprints { get; init; }

    /// <summary>Plans executed in this run (duplicates included; simulations not counted).</summary>
    public int PlansSent { get; init; }

    /// <summary>Plans that committed in this run (not duplicates).</summary>
    public int PlansCommitted { get; init; }

    /// <summary>Plans that came back <see cref="ExecutionResult.Duplicate"/>.</summary>
    public int PlansDuplicate { get; init; }

    /// <summary>Steps of the plans executed in this run.</summary>
    public int Steps { get; init; }

    /// <summary>Every lane, with its last committed plan.</summary>
    public IReadOnlyList<DemoLaneReport> Lanes { get; init; } = [];

    /// <summary>The bank entries left open as the accountant's inbox (the last two imported days).</summary>
    public IReadOnlyList<Guid> RecentBankEntries { get; init; } = [];

    /// <summary>The receipts without a reference from an unknown payer, left open.</summary>
    public IReadOnlyList<Guid> UnidentifiedBankEntries { get; init; } = [];

    /// <summary>Actor substitutions made for missing tokens (<c>api</c>); empty in process.</summary>
    public IReadOnlyList<string> Substitutions { get; init; } = [];

    /// <summary>Vendors whose bank account stays pending (<c>api</c> with the owner's token only); empty otherwise.</summary>
    public IReadOnlyList<Guid> PendingVendorBankAccounts { get; init; } = [];

    /// <summary>The <c>verify</c> that follows a complete <c>generate</c>; null otherwise.</summary>
    public DemoVerifyReport? Verification { get; init; }

    /// <summary>Every time-dependent part; the rest of the report is equal for equal runs (DD10).</summary>
    public DemoTimings? Timings { get; init; }

    /// <summary>
    /// The report as JSON (the <c>--report</c> file), camelCase, with every time-dependent value under the top-level
    /// property <c>timings</c> and nowhere else.
    /// </summary>
    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, ReportJson);

    private static readonly System.Text.Json.JsonSerializerOptions ReportJson = new(KernelJson.Options) { WriteIndented = true };
}
