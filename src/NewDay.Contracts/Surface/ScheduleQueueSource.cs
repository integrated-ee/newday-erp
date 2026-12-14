using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The home queue's schedule items (spec currencies §8 decisions 5–8, #740): one item <c>schedule:{code}</c> per
/// schedule whose latest occurrence was refused while it is open. It pages the list index
/// <see cref="ScheduleReadNames.OpenRefusals"/> for the scope's company (at most <see cref="MaxRows"/> entries) and reads
/// each listed schedule's record: the item is open while the schedule is enabled and its record version equals the stamp
/// of the run state (<see cref="ScheduleRunState.LastScheduleVersion"/>), or the state has no stamp (a record stored before
/// #740). Up to <see cref="SingleReads"/> listed schedules are read one by one; more, and the company's schedules are read
/// once and joined in memory. The title is built from the catalogue (<see cref="ErrorTexts"/>), never from a stored
/// message. The host registers the source only where SchedulerModule declares the index (§8.9); where a read's services
/// hold a catalogue without it, the source gives no items. Reads only.
/// </summary>
/// <param name="texts">The catalogue texts the titles are built from.</param>
public sealed class ScheduleQueueSource(ErrorTexts texts) : IQueueSource
{
    /// <summary>The most index entries a read pages, as the schedule list reads at most this many schedules.</summary>
    public const int MaxRows = 5000;

    /// <summary>The most listed schedules whose records are read one by one; beyond it the company's schedules are read once.</summary>
    public const int SingleReads = 8;

    private const int PageSize = 500;

    private static readonly QueueActor Scheduler = new("system", "Scheduler");

    private static readonly string UpdateCommand = ContractNameAttribute.Of(typeof(UpdateSchedule))!;

    private readonly ErrorTexts _texts = texts ?? throw new ArgumentNullException(nameof(texts));

    /// <inheritdoc />
    public async Task<IReadOnlyList<QueueItemResponse>> ItemsAsync(ReadScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Company.Value == Guid.Empty
            || scope.Services?.GetService<ModuleCatalog>() is { } catalog && !catalog.ListIndexes.ContainsKey(ScheduleReadNames.OpenRefusals))
        {
            return [];
        }

        var listed = new List<ScheduleRunState>();
        var read = new ListIndexRead(ScheduleReadNames.OpenRefusals, ListKeys.Company(scope.Company), PageSize) { Descending = true };
        for (var seen = 0; seen < MaxRows;)
        {
            read = read with { Limit = Math.Min(PageSize, MaxRows - seen) };
            var page = await scope.State.ListIndexAsync(scope.Tenant, read, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                if (row.Row.State is ScheduleRunState state && IsOpenRefusal(state))
                {
                    listed.Add(state);
                }
            }

            seen += page.Count;
            if (page.Count < read.Limit)
            {
                break;
            }

            read = read with { After = page[^1].Cursor };
        }

        var schedules = await SchedulesAsync(scope, listed, cancellationToken).ConfigureAwait(false);
        var items = new List<QueueItemResponse>(listed.Count);
        foreach (var state in listed)
        {
            if (schedules.TryGetValue(state.Code, out var record) && Item(state, record) is { } item)
            {
                items.Add(item);
            }
        }

        return items;
    }

    /// <summary>A run state whose latest occurrence was refused, not by an approver, under a valid schedule code.</summary>
    private static bool IsOpenRefusal(ScheduleRunState state) =>
        state.LastOutcome == ScheduleRunOutcome.Refused
        && !(state.LastErrors.Count > 0 && state.LastErrors[0].Code == ApprovalErrorCodes.Rejected)
        && Schedules.IsValidCode(state.Code);

    /// <summary>
    /// The listed schedules' records by code: read one by one for a few, else the company's schedules read once (at most
    /// <see cref="MaxRows"/>, as the schedule list reads) and joined in memory.
    /// </summary>
    private static async Task<Dictionary<string, StateRow>> SchedulesAsync(ReadScope scope, List<ScheduleRunState> listed, CancellationToken cancellationToken)
    {
        var byCode = new Dictionary<string, StateRow>(StringComparer.Ordinal);
        if (listed.Count <= SingleReads)
        {
            foreach (var state in listed)
            {
                if (await scope.State.GetStateAsync(scope.Tenant, Schedules.Record(scope.Company, state.Code), cancellationToken).ConfigureAwait(false) is { } record)
                {
                    byCode[state.Code] = record;
                }
            }

            return byCode;
        }

        var wanted = listed.Select(s => s.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var record in await scope.AllStatesAsync(Schedules.Category, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
        {
            if (record.State is ScheduleState schedule && wanted.Contains(schedule.Code) && record.Stream == Schedules.Record(scope.Company, schedule.Code))
            {
                byCode[schedule.Code] = record;
            }
        }

        return byCode;
    }

    /// <summary>The item of a listed run state while its refusal is open (decision 5), else null.</summary>
    private QueueItemResponse? Item(ScheduleRunState state, StateRow record)
    {
        // The schedule's side is read, not folded: enabled, and not saved since the refusal was recorded.
        if (record.State is not ScheduleState schedule
            || !schedule.Enabled
            || (state.LastScheduleVersion is { } stamp && stamp != record.Version))
        {
            return null;
        }

        var first = state.LastErrors.Count > 0 ? state.LastErrors[0].Stored : null;
        var title = first is null
            ? $"Schedule {schedule.Name} did not run."
            : $"Schedule {schedule.Name} did not run: {_texts.Fill(first.Code, first.Args)}";
        return new QueueItemResponse(
            "schedule:" + state.Code,
            title,
            first?.SuggestedCommand ?? UpdateCommand,
            Scheduler,
            state.RefusedSince ?? state.LastOccurrence,
            "waiting");
    }
}
