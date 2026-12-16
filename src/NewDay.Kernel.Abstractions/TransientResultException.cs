namespace NewDay.Kernel;

/// <summary>
/// Thrown by a caller that records refusals for good (a worker, a subscriber) when the kernel answered with a transient
/// result (<see cref="ExecutionResult.IsTransient"/>: <see cref="KernelErrorCodes.LocksExhausted"/>,
/// docs/specs/slice-4/period-close.md decision 18). Nothing was written and the refusal was not stored, so the work is
/// retried the way a kernel conflict is: the exception propagates and the subscriber delivers the event again. Hosts
/// that tell transient failures from others count it as transient.
/// </summary>
public sealed class TransientResultException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TransientResultException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public TransientResultException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public TransientResultException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a transient result.</summary>
    /// <param name="result">The result.</param>
    public TransientResultException(ExecutionResult result)
        : base(Describe(result))
    {
        Result = result;
    }

    /// <summary>The transient result, when the exception was made from one.</summary>
    public ExecutionResult? Result { get; }

    /// <summary>Throws when <paramref name="result"/> is transient; otherwise does nothing.</summary>
    /// <param name="result">The kernel's result.</param>
    /// <exception cref="TransientResultException">The result is transient.</exception>
    public static void ThrowIfTransient(ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsTransient)
        {
            throw new TransientResultException(result);
        }
    }

    private static string Describe(ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return $"Plan {result.PlanId:D} was not committed for a reason of the moment; it is retried with the same ids: "
            + string.Join("; ", result.Errors.Select(e => e.Code + " " + e.Message));
    }
}
