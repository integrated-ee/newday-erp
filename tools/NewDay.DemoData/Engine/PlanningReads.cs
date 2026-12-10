using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Planning;

namespace NewDay.DemoData;

/// <summary>
/// The one read a module may make (docs/specs/demo-data.md 1.2, 4b.6, decision 31): <c>planning.proposals</c> of the
/// weekly MRP run, every page, on the target's committed state. A refusal is the read's errors.
/// </summary>
/// <param name="Rows">The proposals, in the read's order.</param>
/// <param name="Errors">The read's errors when it was refused; empty when it answered.</param>
internal sealed record PlanningReadResult(IReadOnlyList<PlannedProposal> Rows, IReadOnlyList<TypedError> Errors);

/// <summary>What the planner takes of a row of <c>planning.proposals</c> (<see cref="ProposalRow"/>): the fields 4b.6 saves.</summary>
internal sealed record PlannedProposal(
    string Id,
    ProposalKind Kind,
    string ItemNo,
    string? Alternative,
    Guid? VendorId,
    string? Currency,
    decimal? UnitPrice,
    decimal Quantity,
    DateOnly? StartDate,
    DateOnly? OrderDate,
    DateOnly DueDate,
    string Basis)
{
    public static PlannedProposal Of(ProposalRow r) =>
        new(r.Id, r.Kind, r.ItemNo, r.Alternative, r.VendorId, r.Currency, r.UnitPrice, r.Quantity, r.StartDate, r.OrderDate, r.DueDate, r.Basis);
}

/// <summary>
/// A proposal set the target holds (4b.6, DD120): what was saved, so a resumed run rebuilds the save of an MRP day it
/// already planned from the set instead of reading the plan again on later state.
/// </summary>
/// <param name="Basis">The saved basis.</param>
/// <param name="Proposals">The saved proposals, in their order, field for field as the save took them.</param>
internal sealed record StoredProposalSet(string? Basis, IReadOnlyList<ProposalInput> Proposals);

/// <summary>
/// The reads of <c>manufacturing@1</c> (4b.6) as its planner sees them: synchronous, because a stock-stage plan is decided
/// inside the stage's enumeration. A refused read stops the run with <c>demo.planning-read-refused</c>.
/// </summary>
internal interface IPlanningReads
{
    /// <summary>Every proposal of the plan read; stops the run when the read is refused or the target does not answer.</summary>
    IReadOnlyList<PlannedProposal> Proposals(DateOnly asOf, string locationCode, IReadOnlyList<string> itemNos, int horizonDays);

    /// <summary>The proposal set saved under <paramref name="setId"/>, or null.</summary>
    StoredProposalSet? Set(string setId);

    /// <summary>
    /// True while a resumed run is still before its resume point (erratum DME29): every plan so far came back a duplicate
    /// and the target's newest issued command has not come back yet, so the day being planned was planned before.
    /// </summary>
    bool Replaying { get; }
}

/// <summary>
/// Where a resumed run continues (erratum DME29): the newest command a person or an agent committed in the company before
/// the run, read once at its start. The point is reached when a plan's result holds that command (a step or a follow-up)
/// or when a plan commits anew; a fresh run starts past it.
/// </summary>
internal sealed class DemoResumePoint(Guid? last)
{
    private readonly Lock _gate = new();
    private bool _reached = last is null;

    /// <summary>A fresh run: nothing to replay.</summary>
    public static DemoResumePoint None => new(null);

    /// <summary>Whether the run has passed its resume point.</summary>
    public bool Reached
    {
        get
        {
            lock (_gate)
            {
                return _reached;
            }
        }
    }

    /// <summary>Takes a plan's result as it came back from the target.</summary>
    public void Saw(ExecutionResult result)
    {
        lock (_gate)
        {
            if (!_reached && result.Committed && (!result.Duplicate || result.Steps.Any(s => s.Command.CommandId == last)))
            {
                _reached = true;
            }
        }
    }
}

/// <summary>The engine's <see cref="IPlanningReads"/> over its target.</summary>
internal sealed class TargetPlanningReads(DemoTarget target, DemoRun run, DemoResumePoint resume, Action<DateOnly>? onRead, CancellationToken cancellationToken) : IPlanningReads
{
    /// <inheritdoc />
    public bool Replaying => !resume.Reached;

    /// <summary>The filters of the read (4b.6 step 1).</summary>
    public static IReadOnlyDictionary<string, string> Filters(DateOnly asOf, string locationCode, IReadOnlyList<string> itemNos, int horizonDays) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["locationCode"] = locationCode,
            ["itemNo"] = string.Join(",", itemNos),
            ["asOf"] = asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["horizonDays"] = horizonDays.ToString(CultureInfo.InvariantCulture),
        };

    public IReadOnlyList<PlannedProposal> Proposals(DateOnly asOf, string locationCode, IReadOnlyList<string> itemNos, int horizonDays)
    {
        PlanningReadResult result;
        onRead?.Invoke(asOf);
        try
        {
            // Sync over async: the stage enumerates its plans one at a time and the engine awaits with ConfigureAwait(false),
            // so no context is captured.
            result = target.ReadProposalsAsync(run, asOf, Filters(asOf, locationCode, itemNos, horizonDays), cancellationToken).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or System.Text.Json.JsonException)
        {
            throw new StopRun(DemoRunStatus.Failed, Unavailable("The planning read could not be made: " + e.Message));
        }

        if (result.Errors.Count > 0)
        {
            throw new StopRun(DemoRunStatus.Failed, new TypedError(
                "demo.planning-read-refused",
                "The weekly planning read (planning.proposals) was refused; nothing of the day's plan was saved.",
                "itemNo",
                "planning-read-answers",
                args: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["day"] = asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["locationCode"] = locationCode,
                    ["itemNo"] = string.Join(",", itemNos),
                    ["errors"] = string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Field} {e.Rule}: {e.Message}")),
                }));
        }

        return result.Rows;
    }

    public StoredProposalSet? Set(string setId)
    {
        try
        {
            return target.FindProposalSetAsync(run, setId, cancellationToken).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or System.Text.Json.JsonException)
        {
            throw new StopRun(DemoRunStatus.Failed, Unavailable("The proposal set " + setId + " could not be read: " + e.Message));
        }
    }

    private static TypedError Unavailable(string reason) => new(
        "demo.target-unavailable",
        "The server does not answer as a New Day server.",
        "--url",
        "server-answers",
        args: new Dictionary<string, string>(StringComparer.Ordinal) { ["reason"] = reason });
}

/// <summary>The planning reads of an in-process target (memory, local): the module's own query and the set's state.</summary>
internal static class InProcessPlanningReads
{
    public static async Task<PlanningReadResult> ReadAsync(ReadScope scope, ModuleCatalog catalog, IReadOnlyDictionary<string, string> filters, CancellationToken cancellationToken)
    {
        var query = catalog.Queries.Single(q => q.Name == PlanningReadNames.Proposals);
        var rows = new List<PlannedProposal>();
        string? after = null;
        try
        {
            do
            {
                var page = await query.Read(scope, new QueryRequest(filters, after, QueryDefinition.MaxLimit), cancellationToken).ConfigureAwait(false);
                rows.AddRange(page.Rows.Cast<ProposalRow>().Select(PlannedProposal.Of));
                after = page.Next;
            }
            while (after is not null);
        }
        catch (QueryRefusedException e)
        {
            return new PlanningReadResult([], [e.Error]);
        }

        return new PlanningReadResult(rows, []);
    }

    public static async Task<StoredProposalSet?> FindAsync(IStateStore state, DemoRun run, string setId, CancellationToken cancellationToken)
    {
        var row = await state.GetStateAsync(run.Tenant, PlanningStreams.ProposalSet(run.Company, setId), cancellationToken).ConfigureAwait(false);
        if (row?.State is not ProposalSetState { Saved: { } saved })
        {
            return null;
        }

        return new StoredProposalSet(saved.Basis, [.. saved.Proposals.Select(p => new ProposalInput(
            p.Id, p.Kind, p.ItemNo, p.DueDate, p.Quantity, p.Batches, p.StartDate, p.OrderDate, p.BomAlternative, p.VendorId, p.UnitPrice, p.Currency))]);
    }
}
