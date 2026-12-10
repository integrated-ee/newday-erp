using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>
/// A scenario's planner (docs/specs/demo-data.md 4.2): it plans for the scenario's built-in modules together, from the world
/// it keeps, and takes the kernel's results back through <see cref="Apply"/>. <see cref="ProjectsCompany"/> plans
/// <c>projects-company@*</c>, <see cref="TradingCompany"/> plans <c>trading-company@1</c>.
/// </summary>
internal interface IDemoPlanner
{
    /// <summary>The bank lines of the last two statement days, left for the accountant.</summary>
    IReadOnlyList<Guid> RecentBankEntries { get; }

    /// <summary>Receipts from an unknown payer, left open.</summary>
    IReadOnlyList<Guid> UnidentifiedBankEntries { get; }

    /// <summary>The scenario's calendar.</summary>
    bool IsWorkingDay(DateOnly day);

    /// <summary>The setup plans, serial, on the day before Start; each is decided after the one before it applied.</summary>
    IEnumerable<PlanDraft> Setup();

    /// <summary>
    /// The plans of one stage of a day. A parallel stage's are all decided before any of them runs; the serial stock stage's
    /// (2b) are enumerated one at a time, each after the one before it applied.
    /// </summary>
    IEnumerable<PlanDraft> Plans(DateOnly day, DemoStage stage);

    /// <summary>The close stage of a day, serial.</summary>
    IEnumerable<PlanDraft> Close(DateOnly day);

    /// <summary>Takes a committed plan's result into the world.</summary>
    void Apply(PlanDraft draft, ExecutionResult result);
}
