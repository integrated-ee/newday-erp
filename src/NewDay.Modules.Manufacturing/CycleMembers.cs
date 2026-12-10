using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// Cycle membership for postings (docs/specs/manufacturing.md, "Cyclic production (M3b)"): whether an item is a member of a
/// production cycle, a member stream's last settled unit cost, and the <c>cost-cycle-order</c> index rows a posting on a
/// cycle order writes. Pure.
/// </summary>
internal static class CycleMembers
{
    /// <summary>How far back a cycle output looks for its stream's last settled period.</summary>
    private const int LookBackMonths = 36;

    /// <summary>True when the item is a member of a production cycle.</summary>
    public static bool IsMember(CompanyId company, string itemNo, IReadContext reads) =>
        CycleOf(company, itemNo, reads) is not null;

    /// <summary>The cycle the item is a member of, or null.</summary>
    public static ProductionCycle? CycleOf(CompanyId company, string itemNo, IReadContext reads) =>
        reads.Get<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(company, itemNo))?.Cycle;

    /// <summary>The <c>yyyy-MM</c> key of a date's month.</summary>
    public static string Period(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>The first day of the month of a date.</summary>
    public static DateOnly MonthStart(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>The stream's unit cost of the latest settled period before the month of <paramref name="date"/>, or null.</summary>
    public static decimal? LastSettledUnitCost(CompanyId company, string itemNo, string locationCode, DateOnly date, IReadContext reads)
    {
        var month = MonthStart(date);
        for (var i = 1; i <= LookBackMonths; i++)
        {
            var period = Period(month.AddMonths(-i));
            if (reads.Get<CostCycleStreamState>(InventoryM3bStreams.CostCycleStream(company, itemNo, locationCode, period)) is { } settled)
            {
                return settled.UnitCost;
            }
        }

        return null;
    }

    /// <summary>The member items an order consumes or outputs (its components, outputs and the given posted items), ordinal order.</summary>
    public static IReadOnlyList<string> OfOrder(CompanyId company, ProductionOrderState order, IEnumerable<string?> posted, IReadContext reads) =>
        [.. order.Components.Select(c => c.ItemNo).Concat(order.Outputs.Select(o => o.ItemNo)).Concat(posted.OfType<string>())
            .Distinct(StringComparer.Ordinal).Where(i => IsMember(company, i, reads)).Order(StringComparer.Ordinal)];

    /// <summary>Adds the index rows <c>cost-cycle-order/{company}:{member}:{period}:{order}</c> of a posting (decisions 61 and 80).</summary>
    public static Decision Index(CompanyId company, string orderNo, DateOnly date, IReadOnlyList<string> members, Decision decision)
    {
        var period = Period(date);
        foreach (var member in members)
        {
            decision = decision.AndSave(InventoryM3bStreams.CostCycleOrder(company, member, period, orderNo), new CostCycleOrderRow(member, period, orderNo));
        }

        return decision;
    }
}

/// <summary>Answers <see cref="InventorySlots.CycleMembers"/> from the production graph.</summary>
internal sealed class CycleMemberProvider : IChainedProvider<CycleMemberRequest, bool>
{
    public bool Provide(CycleMemberRequest request, bool previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        return previous || CycleMembers.IsMember(request.Company, request.ItemNo, reads);
    }
}
