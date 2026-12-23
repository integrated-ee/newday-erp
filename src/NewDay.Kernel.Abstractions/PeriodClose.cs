namespace NewDay.Kernel;

/// <summary>How much a close blocker weighs (spec docs/specs/slice-4/period-close.md).</summary>
public enum CloseBlockerSeverity
{
    /// <summary>Refuses <c>period.close</c> until it is resolved.</summary>
    Hard,

    /// <summary>Shown by the preview and recorded on <see cref="PeriodClosed.Warnings"/>; does not refuse the close.</summary>
    Warning,
}

/// <summary>One close step a module reports as not done for the period being closed.</summary>
/// <param name="Severity">Hard (refuses the close) or warning.</param>
/// <param name="Subject">What it is about (a date, a project code, <c>{returnCode}:{periodStart}</c>, ...); orders and tells apart blockers of one code.</param>
/// <param name="Error">
/// The module's typed error: its own code, an English message, field <c>start</c> (the close command's field), a rule,
/// the command that resolves it and its args.
/// </param>
public sealed record CloseBlocker(CloseBlockerSeverity Severity, string Subject, TypedError Error);

/// <summary>What the close-blockers slot is asked: the company and the period to close.</summary>
/// <param name="Company">The company.</param>
/// <param name="Start">The period's first day.</param>
/// <param name="End">The period's last day.</param>
public sealed record CloseBlockersRequest(CompanyId Company, DateOnly Start, DateOnly End);

/// <summary>The kernel's period-close extension points.</summary>
public static class PeriodSlots
{
    /// <summary>
    /// The close steps that are not done for a period (<c>period.close-blockers</c>). Chained: starts empty; each module
    /// returns the list it was given plus its own blockers. The kernel refuses one that drops a blocker (its code and
    /// subject) or makes a hard one a warning (erratum #909). Providers are pure and read through the command's read
    /// context, so what they read is in <c>period.close</c>'s read set. The kernel sorts the result by error code, then
    /// subject (ordinal).
    /// </summary>
    public static readonly ProviderSlot<CloseBlockersRequest, IReadOnlyList<CloseBlocker>> CloseBlockers =
        ProviderSlot.Chained<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>(
            "period.close-blockers",
            _ => [],
            keeps: blockers => blockers.Select(b => new KeptAnswer($"{b.Error.Code} ({b.Subject})", b.Severity == CloseBlockerSeverity.Hard ? 1 : 0)));
}
