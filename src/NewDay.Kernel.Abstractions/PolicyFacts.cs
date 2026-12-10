namespace NewDay.Kernel;

/// <summary>
/// Derives the policy facts of a command (spec docs/specs/policy-order-totals.md decision 1): one instance of
/// <typeparamref name="TFacts"/> for one decided command. Pure: no I/O, no clock, no randomness; it reads only through
/// <c>reads</c>, and every read joins the step's read set.
/// </summary>
/// <typeparam name="TCommand">The command type.</typeparam>
/// <typeparam name="TFacts">The facts record.</typeparam>
public interface IPolicyFacts<TCommand, TFacts>
    where TCommand : Command
    where TFacts : class
{
    /// <summary>Derives the facts of a decided command (after its defaulters).</summary>
    /// <param name="decided">The command as the step ran it.</param>
    /// <param name="reads">The read context, as the step's handler saw it.</param>
    TFacts Derive(TCommand decided, IReadContext reads);
}
