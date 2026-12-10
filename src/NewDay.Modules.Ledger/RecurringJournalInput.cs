using NewDay.Kernel;

namespace NewDay.Modules.Ledger;

/// <summary>
/// The scheduler's <see cref="IScheduledInput"/> of <c>journal.post-recurring</c>: fills the posting date with the
/// occurrence's date in the schedule's time zone, keeping the step's command id and code. No I/O.
/// </summary>
public sealed class RecurringJournalInput : IScheduledInput
{
    /// <inheritdoc />
    public string Command => ContractNameAttribute.Of(typeof(PostRecurringJournal))!;

    /// <inheritdoc />
    public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = request.Command is PostRecurringJournal partial
            ? new ScheduledInputResult(partial with { PostingDate = request.OccurrenceDate }, [])
            : new ScheduledInputResult(
                null,
                [new TypedError(ScheduleErrorCodes.InvalidArguments, $"The step is not {Command}.", $"steps[{request.Step}].arguments", "scheduled-input-command")]);
        return Task.FromResult(result);
    }
}
