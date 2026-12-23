using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>The current cycles of a company and their periods with cycle activity (docs/specs/manufacturing.md, M3b). Pure.</summary>
internal static class Cycles
{
    /// <summary>How many open months before a period the settlement reads (more is refused <c>cost.cycle-history-too-long</c>, E79).</summary>
    public const int MaxMonths = 24;

    /// <summary>True when more than <see cref="MaxMonths"/> open months lie before <paramref name="start"/> (after the last closed period, from the cycle's <c>formedOn</c>).</summary>
    public static bool HistoryTooLong(ProductionCycle cycle, DateOnly start, PeriodCalendar? calendar)
    {
        var formed = CycleMembers.MonthStart(cycle.FormedOn);
        var count = 0;
        for (var month = CycleMembers.MonthStart(start).AddMonths(-1); month >= formed; month = month.AddMonths(-1))
        {
            if (calendar?.Find(month) is { Status: PeriodStatus.Closed })
            {
                return false;
            }

            if (++count > MaxMonths)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The company's current cycles, by key.</summary>
    public static IReadOnlyList<ProductionCycle> Of(CompanyId company, IReadContext reads)
    {
        var keys = reads.Get<RecordKeys>(CycleSettlementStreams.GraphDirectory(company))?.Keys ?? [];
        var cycles = new SortedDictionary<string, ProductionCycle>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var item = key[(key.IndexOf(':', StringComparison.Ordinal) + 1)..];
            if (reads.Get<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(company, item))?.Cycle is { } cycle && cycle.Key == item)
            {
                cycles[cycle.Key] = cycle;
            }
        }

        return [.. cycles.Values];
    }

    /// <summary>
    /// The open months of a cycle up to <paramref name="last"/>, oldest first: after the last closed period and from its
    /// <c>formedOn</c>; the oldest <see cref="MaxMonths"/> of them, so the worker settles from the oldest open month on and
    /// none is skipped (erratum E79).
    /// </summary>
    public static IReadOnlyList<DateOnly> OpenMonths(ProductionCycle cycle, DateOnly last, PeriodCalendar? calendar)
    {
        var formed = CycleMembers.MonthStart(cycle.FormedOn);
        var months = new List<DateOnly>();
        for (var month = CycleMembers.MonthStart(last); month >= formed; month = month.AddMonths(-1))
        {
            if (calendar?.Find(month) is { Status: PeriodStatus.Closed })
            {
                break;
            }

            months.Add(month);
        }

        months.Reverse();
        return months.Count > MaxMonths ? months.GetRange(0, MaxMonths) : months;
    }
}

/// <summary>The hard close blocker <c>cost.cycle-unsettled</c> (through <see cref="PeriodSlots.CloseBlockers"/>).</summary>
/// <param name="options">The cycle settlement's options (the build that reads every line's value, MF339).</param>
internal sealed class CycleCloseBlockers(CycleSettlementOptions options) : IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
{
    public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(reads);
        var blockers = previous.ToList();
        foreach (var cycle in Cycles.Of(request.Company, reads))
        {
            var start = CycleMembers.MonthStart(request.Start);
            if (CycleMembers.MonthStart(cycle.FormedOn) > start)
            {
                continue;
            }

            var status = CycleSettlement.StatusOf(request.Company, cycle, start, reads, checkPrevious: true, readAll: options.ReadAllLineValues);
            if (!status.System.Activity || status.Value == CycleStatus.Settled)
            {
                continue;
            }

            var reason = status.Value switch
            {
                CycleStatus.Stale => "stale",
                CycleStatus.Singular => "singular",
                CycleStatus.Negative => "negative",
                CycleStatus.Previous => "previous",
                CycleStatus.Posting => "posting",
                _ => "not-run",
            };
            var items = string.Join(",", cycle.Members);
            blockers.Add(new CloseBlocker(
                CloseBlockerSeverity.Hard,
                cycle.Key,
                new TypedError(
                    CycleErrors.Unsettled,
                    $"The production cycle {cycle.Key} ({items}) is not settled for {status.Period}.",
                    "start",
                    "production-cycles-settled",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(SettleCostCycle))!, $"Settle the cycle {cycle.Key} for {status.Period} (cycleKey {cycle.Key}, period {ManufacturingRules.Day(start)})."),
                    ErrorArgs.Of(("cycle", cycle.Key), ("items", items), ("period", status.Period), ("reason", reason)))));
        }

        return blockers;
    }
}

/// <summary>Answers <see cref="InventorySlots.CyclePlans"/>: what the costing worker's period-end pass sends (erratum E61).</summary>
/// <param name="options">The cycle settlement's options (the build that reads every line's value, MF339).</param>
internal sealed class CyclePlanProvider(CycleSettlementOptions options) : IChainedProvider<CyclePlanRequest, IReadOnlyList<CyclePlan>>
{
    public IReadOnlyList<CyclePlan> Provide(CyclePlanRequest request, IReadOnlyList<CyclePlan> previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(reads);
        var plans = previous.ToList();
        var calendar = reads.Get<PeriodCalendar>(Periods.Calendar(request.Company));
        var last = CycleMembers.MonthStart(request.Today).AddMonths(-1);
        foreach (var cycle in Cycles.Of(request.Company, reads))
        {
            // Every settlement and every page of one saves the month's record.
            long Settlements(DateOnly month) => reads.GetWithVersion<CostCycleState>(InventoryM3bStreams.CostCycle(request.Company, cycle.Key, CycleMembers.Period(month))).Version;

            // Oldest first: a month is reached only when every earlier month with activity is settled.
            foreach (var month in Cycles.OpenMonths(cycle, last, calendar))
            {
                var status = CycleSettlement.StatusOf(request.Company, cycle, month, reads, readAll: options.ReadAllLineValues);
                if (!status.System.Activity)
                {
                    continue;
                }

                if (status.System.Pending is not null)
                {
                    break;
                }

                if (status.Settlement is { Basis: CycleBasis.Fixed, FixedReason: CycleFixedReason.Previous } && status.Value is CycleStatus.Settled or CycleStatus.Stale)
                {
                    // Fixed only because an earlier period was unsettled, which it no longer is: back to solved, but only
                    // when the solved system is regular and non-negative, so a run that would be refused is not sent
                    // again under the same id every pass; otherwise it stays fixed (a stale one is rerun fixed).
                    if (CycleSettlement.Solve(status.System, null) is { } solved && CycleSettlement.FirstNegative(status.System, solved) is null)
                    {
                        plans.Add(new CyclePlan(cycle.Key, month, false, status.System.Fingerprint(CycleBasis.Solved), null) { Settlements = Settlements(month) });
                        break;
                    }

                    if (status.Value == CycleStatus.Settled)
                    {
                        continue;
                    }
                }
                else if (status.Value == CycleStatus.Settled)
                {
                    continue;
                }

                if (status.Value is CycleStatus.Singular or CycleStatus.Negative)
                {
                    break;
                }

                bool? fixedValues = status.Settlement?.Basis == CycleBasis.Fixed ? true : null;
                plans.Add(new CyclePlan(cycle.Key, month, fixedValues, status.Fingerprint, status.Settlement?.Fingerprint == status.Fingerprint ? status.Settlement.Cursor : null) { Settlements = Settlements(month) });
                break;
            }
        }

        return plans;
    }
}
