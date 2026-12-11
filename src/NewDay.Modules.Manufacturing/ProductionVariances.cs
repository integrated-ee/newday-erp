using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// <c>production.settle-variances</c> (docs/specs/manufacturing.md, "Variances (standard outputs)"): the variances of a
/// standard order's outputs as of a period's end, cumulatively over the periods up to it, less what earlier settlements
/// posted, in one <c>CA</c> entry dated the period's last day. Oldest period first; a second run on the same fingerprint
/// is <c>production.cost-up-to-date</c>. Reads only the production cost stream and its own settlements (MF165).
/// </summary>
internal static class ProductionVariances
{
    private static readonly VarianceType[] Types = Enum.GetValues<VarianceType>();

    /// <summary>True for a standard order with a standard output or a close: it has variances to settle.</summary>
    public static bool Relevant(ProductionCostState state) =>
        state.Detail?.Standard == true && (state.Outputs.Any(o => o.StandardCredit is not null) || state.ClosedOn is not null);

    /// <summary>The order's fingerprint up to the month of <paramref name="period"/>: its last row and notice dated in or before it.</summary>
    public static string Fingerprint(ProductionCostState state, DateOnly period)
    {
        var marks = state.Marks.Where(m => m.Period <= period).ToArray();
        var row = marks.Length == 0 ? 0 : marks.Max(m => m.Row);
        var notice = marks.Length == 0 ? 0 : marks.Max(m => m.Notice);
        return string.Create(CultureInfo.InvariantCulture, $"{row}:{notice}");
    }

    /// <summary>True when the order has variances to settle for the month: a standard output or close by its end, and a fingerprint its settlements have not seen.</summary>
    public static bool Unsettled(ProductionCostState state, ProductionVarianceState? settlements, DateOnly period)
    {
        var end = End(period);
        var has = state.Detail?.Standard == true
            && (state.Outputs.Any(o => o.StandardCredit is not null && (o.Date ?? DateOnly.MinValue) <= end) || (state.ClosedOn is { } closed && closed <= end));
        return has && settlements?.LastFingerprint(period) != Fingerprint(state, period);
    }

    /// <summary>The months of the order's activity up to <paramref name="last"/>, oldest first.</summary>
    public static IEnumerable<DateOnly> Months(ProductionCostState state, DateOnly last) =>
        state.Marks.Select(m => m.Period).Where(p => p <= last).Distinct().Order();

    public static DateOnly End(DateOnly period) => period.AddMonths(1).AddDays(-1);

    public static Decision Settle(SettleProductionVariances c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var state = string.IsNullOrEmpty(c.OrderNo) ? null : ProductionCostRows.Get(reads, company, c.OrderNo);
        if (state is null)
        {
            return Decision.Refuse(ProductionOrders.NotFound(c.OrderNo));
        }

        var period = FixedOverhead.Month(c.Period);
        var end = End(period);
        var stream = ProductionStreamsM2.Variance(company, c.OrderNo);
        var settlements = reads.Get<ProductionVarianceState>(stream);
        foreach (var earlier in Months(state, period.AddMonths(-1)))
        {
            if (Unsettled(state, settlements, earlier))
            {
                var text = FixedOverhead.Text(earlier);
                return Decision.Refuse(new TypedError(
                    ProductionErrors.VariancePreviousUnsettled,
                    $"Settle the variances of {c.OrderNo} for {text} first.",
                    "period",
                    "oldest-period-first",
                    new SuggestedCommand(ManufacturingRules.Name<SettleProductionVariances>(), $"Settle {c.OrderNo} for {text} (period {ManufacturingRules.Day(earlier)})."),
                    ErrorArgs.Of(("period", text), ("order", c.OrderNo))));
            }
        }

        if (!Unsettled(state, settlements, period))
        {
            return Decision.Refuse(new TypedError(
                ProductionErrors.CostUpToDate,
                $"The variances of {c.OrderNo} for {FixedOverhead.Text(period)} are settled on its current cost.",
                "period",
                "settlement-changes",
                args: ErrorArgs.Of(("order", c.OrderNo), ("period", FixedOverhead.Text(period)))));
        }

        var currency = ManufacturingRules.AccountingCurrency(reads);
        var (cumulative, active, closedWithoutOutput) = Cumulative(state, end, currency.Decimals);

        // A co-product order (MF130, errata E37 and E53+) settles per co-product: each item's cumulative variance less
        // what it posted, over the items active now and every item posted before (an item whose outputs were all
        // reversed comes back to 0); the per-type deltas are their sums, so the WIP line always balances the entry.
        ItemVarianceAmount[]? itemDeltas = null;
        VarianceAmount[] deltas;
        if (state.Detail is { Batches: not null, Outputs.Count: > 0 } coProduct)
        {
            var primary = coProduct.Outputs[0].ItemNo;
            var byItem = settlements?.PostedByItemThrough(period, primary) ?? new Dictionary<(string ItemNo, VarianceType Type), decimal>();
            var items = active.Select(o => o.ItemNo)
                .Concat(byItem.Keys.Select(k => k.ItemNo))
                .Append(primary)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            decimal Cumulative(string itemNo, VarianceType type) => closedWithoutOutput
                ? (itemNo == primary ? cumulative[type] : 0m)
                : active.Where(o => o.ItemNo == itemNo).SelectMany(o => o.Variances).Where(v => v.Type == type).Sum(v => v.Amount);
            itemDeltas = [.. items
                .SelectMany(item => Types.Select(t => new ItemVarianceAmount(item, t, Cumulative(item, t) - byItem.GetValueOrDefault((item, t)))))
                .Where(v => v.Amount != 0m)];
            deltas = [.. Types.Select(t => new VarianceAmount(t, itemDeltas.Where(v => v.Type == t).Sum(v => v.Amount))).Where(v => v.Amount != 0m)];
        }
        else
        {
            var posted = settlements?.PostedThrough(period) ?? new Dictionary<VarianceType, decimal>();
            deltas = [.. Types.Select(t => new VarianceAmount(t, cumulative[t] - posted.GetValueOrDefault(t))).Where(v => v.Amount != 0m)];
        }

        var posts = deltas.Length > 0 || itemDeltas is { Length: > 0 };
        var fingerprint = Fingerprint(state, period);
        var setup = state.Detail?.Setup;
        var itemSetups = new Dictionary<string, ManufacturingPostingSetupState>(StringComparer.Ordinal);
        if (posts && itemDeltas is { Length: > 0 })
        {
            foreach (var itemNo in itemDeltas.Select(v => v.ItemNo).Distinct(StringComparer.Ordinal))
            {
                var group = reads.Use<ItemState, string?>(InventoryStreams.Item(company, itemNo), i => i?.ProductGroup);
                var itemSetup = group is null ? null : reads.Get<ManufacturingPostingSetupState>(ManufacturingStreams.PostingSetup(company, group));
                if (itemSetup is null)
                {
                    return Decision.Refuse(new TypedError(
                        ManufacturingErrors.SetupMissing,
                        $"Product group {group ?? itemNo} has no manufacturing posting setup.",
                        "orderNo",
                        "manufacturing-setup-exists",
                        new SuggestedCommand(ManufacturingRules.Name<SetManufacturingPostingSetup>(), "Set the manufacturing posting setup of the group."),
                        ErrorArgs.Of(("group", group ?? itemNo))));
                }

                itemSetups[itemNo] = itemSetup;
            }
        }

        var current = Fingerprint(state, state.Marks.Count == 0 ? period : state.Marks.Max(m => m.Period)) == fingerprint
            && !Months(state, DateOnly.MaxValue).Any(m => m > period && Unsettled(state, settlements, m));

        Decision Finish(string? no)
        {
            var decision = Decision.Emit(stream, new ProductionVariancesSettled(c.OrderNo, period, fingerprint, no, deltas) { Basis = Basis(company, state, active, end, reads), ItemDeltas = itemDeltas });
            if (current)
            {
                decision = decision.AndSave(ProductionStreams.VariancePending(company, c.OrderNo), new ProductionVariancePendingRow(c.OrderNo, false));
            }

            if (no is null || setup is null)
            {
                return decision;
            }

            var reference = new CostObjectRef(CostObjectKinds.ProductionOrder, c.OrderNo);
            var dimensions = state.Detail!.Dimensions;
            // Each co-product's variances go to its own product group's variance accounts (decision 29; #528 refuses missing setup).
            var lines = (itemDeltas is null
                    ? deltas.Select(v => new JournalLine(Account(setup, v.Type), new Money(v.Amount, currency), dimensions, Description: $"{no} {Text(v.Type)}", CostObject: reference))
                    : itemDeltas.Select(v => new JournalLine(Account(itemSetups[v.ItemNo], v.Type), new Money(v.Amount, currency), dimensions, Description: $"{no} {Text(v.Type)} {v.ItemNo}", CostObject: reference)))
                .ToList();
            var wip = -lines.Sum(l => l.Amount.Amount);
            if (wip != 0m)
            {
                lines.Add(new JournalLine(setup.WipAccount, new Money(wip, currency), dimensions, Description: $"{no} WIP", CostObject: reference));
            }

            return decision.AndPost(new JournalEntry(end, [.. lines], no));
        }

        if (posts && ManufacturingRules.CheckPeriod(company, end, ManufacturingRules.Name<SettleProductionVariances>(), reads) is { } periodError)
        {
            return Decision.Refuse(periodError);
        }

        return !posts || setup is null ? Finish(null) : Decision.WithNumber(
                InventoryNumberSeries.For(reads, InventoryNumberSeries.CostAdjustmentKind, InventoryNumberSeries.CostAdjustment, ManufacturingRules.Name<SettleProductionVariances>(), c.Period, end, null),
                number => Finish(number.Value));
    }

    /// <summary>
    /// The cumulative variances by type as of <paramref name="end"/> (what a settlement through that date posts in all): the
    /// variances of the unfrozen standard outputs; an order closed without good output puts its whole charge on the rest
    /// types by element (MF105). Also the active standard outputs and whether the order was closed without output. Pure:
    /// the settlement and the production-order record (docs/specs/production-web.md) read the same figures.
    /// </summary>
    internal static (Dictionary<VarianceType, decimal> Cumulative, ProductionOutputCost[] Active, bool ClosedWithoutOutput) Cumulative(ProductionCostState state, DateOnly end, int decimals)
    {
        var (outputs, charged, closed) = ProductionCosting.AsOf(state, end, decimals);
        var cumulative = Types.ToDictionary(t => t, _ => 0m);
        var active = outputs.Where(o => !o.Frozen && o.StandardCredit is not null).ToArray();
        var closedWithoutOutput = closed && !outputs.Any(o => !o.Frozen && o.Quantity > 0m);
        if (closedWithoutOutput)
        {
            // No good output: the whole charge goes to the rest types by element (MF105).
            cumulative[VarianceType.MaterialCost] += charged.Material;
            cumulative[VarianceType.Overhead] += charged.MaterialOverhead + charged.ManufacturingOverhead;
            cumulative[VarianceType.LabourRate] += charged.Labour;
            cumulative[VarianceType.MachineRate] += charged.Machine;
            cumulative[VarianceType.Subcontracting] += charged.Subcontracting;
        }
        else
        {
            foreach (var variance in active.SelectMany(o => o.Variances))
            {
                cumulative[variance.Type] += variance.Amount;
            }
        }

        return (cumulative, active, closedWithoutOutput);
    }

    /// <summary>
    /// The oldest month whose variances the order has not settled, among the months ended before <paramref name="today"/>
    /// and, for a closed order, any month (#598; the record's <i>Settle variances</i>), or null.
    /// </summary>
    internal static DateOnly? FirstUnsettled(ProductionCostState state, ProductionVarianceState? settlements, DateOnly today)
    {
        // A closed order offers any unsettled period, also one that has not ended (#598, decision 93): its close and
        // any later cost are settled at once, so nothing else will change it.
        var closed = state.ClosedOn is not null;
        foreach (var month in Months(state, DateOnly.MaxValue))
        {
            if ((End(month) < today || closed) && Unsettled(state, settlements, month))
            {
                return month;
            }
        }

        return null;
    }

    /// <summary>
    /// What the settlement's variances were computed from (explain, MF178): the documents of the standard outputs, the
    /// cost version of the order's sheet and, per sheet operation, the hours and rates charged by the date against the
    /// sheet's rates.
    /// </summary>
    private static VarianceBasis Basis(CompanyId company, ProductionCostState state, IEnumerable<ProductionOutputCost> outputs, DateOnly end, IReadContext reads)
    {
        var documents = outputs
            .Select(o => reads.Get<ProductionMovementRow>(ProductionStreams.Movement(company, state.OrderNo, o.Version))?.DocumentNo)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var version = state.Detail?.CostVersion;
        var operations = (state.Detail?.CostSheet?.Operations ?? []).Select(operation =>
        {
            var time = state.Lines.Where(l => l.Kind == ProductionPostingKind.Time && l.OperationNo == operation.OperationNo && l.Date <= end).ToArray();
            var labourHours = time.Sum(l => l.LabourHours);
            var machineHours = time.Sum(l => l.Hours);
            return new VarianceOperationBasis(
                operation.OperationNo,
                operation.WorkCenterCode,
                labourHours,
                labourHours == 0m ? null : ManufacturingRules.Round(time.Sum(l => l.Actual.Labour) / labourHours, 6),
                operation.LabourRate,
                machineHours,
                machineHours == 0m ? null : ManufacturingRules.Round(time.Sum(l => l.Actual.Machine) / machineHours, 6),
                operation.MachineRate);
        }).ToArray();
        return new VarianceBasis(documents, version, operations);
    }

    /// <summary>The variance account of a type.</summary>
    public static string Account(ManufacturingPostingSetupState setup, VarianceType type) => type switch
    {
        VarianceType.MaterialUsage => setup.MaterialUsageVarianceAccount,
        VarianceType.MaterialCost => setup.MaterialCostVarianceAccount,
        VarianceType.LabourRate => setup.LabourRateVarianceAccount,
        VarianceType.LabourEfficiency => setup.LabourEfficiencyVarianceAccount,
        VarianceType.MachineRate => setup.MachineRateVarianceAccount,
        VarianceType.MachineEfficiency => setup.MachineEfficiencyVarianceAccount,
        VarianceType.Overhead => setup.OverheadVarianceAccount,
        _ => setup.SubcontractingVarianceAccount,
    };

    internal static string Text(VarianceType type) => type switch
    {
        VarianceType.MaterialUsage => "material usage",
        VarianceType.MaterialCost => "material cost",
        VarianceType.LabourRate => "labour rate",
        VarianceType.LabourEfficiency => "labour efficiency",
        VarianceType.MachineRate => "machine rate",
        VarianceType.MachineEfficiency => "machine efficiency",
        VarianceType.Overhead => "overhead",
        _ => "subcontracting",
    };

    /// <summary>
    /// <c>production.variance-unsettled</c>: every listed standard order with a month up to <paramref name="end"/> whose
    /// fingerprint its settlements have not seen (the oldest such month).
    /// </summary>
    public static IEnumerable<(string Order, DateOnly Period)> UnsettledOrders(CompanyId company, DateOnly end, IReadContext reads)
    {
        var keys = reads.Get<RecordKeys>(ProductionStreamsM2.VariancePendingDirectory(company))?.Keys ?? [];
        foreach (var key in keys)
        {
            var row = reads.Get<ProductionVariancePendingRow>(StreamId.For(ProductionStreams.VariancePendingCategory, key));
            if (row is not { Pending: true } || ProductionCostRows.Get(reads, company, row.OrderNo) is not { } state)
            {
                continue;
            }

            var settlements = reads.Get<ProductionVarianceState>(ProductionStreamsM2.Variance(company, row.OrderNo));
            foreach (var month in Months(state, FixedOverhead.Month(end)))
            {
                if (Unsettled(state, settlements, month))
                {
                    yield return (row.OrderNo, month);
                    break;
                }
            }
        }
    }
}
