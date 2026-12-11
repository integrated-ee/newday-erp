namespace NewDay.Kernel;

/// <summary>
/// A command that only a person may commit in some cases (docs/specs/reservation-due-date-numbering-rules.md decision 26,
/// #549). The kernel evaluates it for each step whose run context's actor is an agent or a plugin: execute refuses the step
/// with the error before any hook runs; simulate runs the step as for a person and appends the error to its warnings.
/// </summary>
public interface IPersonCommitRule
{
    /// <summary>
    /// The refusal when only a person may commit this command, else null. Pure: from the command's own members alone, no
    /// reads, no context; never throws.
    /// </summary>
    TypedError? PersonRequired();
}
