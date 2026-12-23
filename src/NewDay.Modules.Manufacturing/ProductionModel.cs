using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// What a production movement row carries besides its lines, so <c>production.adjust-cost</c> never reads the order or its
/// postings (docs/specs/manufacturing.md, "What the production cost stream needs is on its own rows").
/// </summary>
/// <param name="Sharing">The order's sharing method.</param>
/// <param name="Outputs">The order's output lines as planned (quantity, weight, role, fixed value).</param>
/// <param name="CostSheet">The cost sheet snapshot of a standard order, or null.</param>
/// <param name="Setup">The manufacturing posting setup snapshot.</param>
/// <param name="Standard">True when the order's primary output is a standard item.</param>
/// <param name="Allowances">The abnormal-loss allowances per component and operation (section 7c).</param>
/// <param name="Progress">The progress reported (a progress row), or null.</param>
/// <param name="Dimensions">The order's dimensions (WIP lines carry them).</param>
/// <param name="ProductGroup">The product posting group of the output item.</param>
public sealed record ProductionMovementDetail(
    [Label("en", "Cost sharing"), Label("et", "Kulu jagamine")] ProductionSharing Sharing,
    [Label("en", "Outputs"), Label("et", "Toodang")] IReadOnlyList<ProductionOutput> Outputs,
    [Label("en", "Standard cost basis"), Label("et", "Standardkulu alus")] CostSheet? CostSheet,
    [Label("en", "Manufacturing posting setup"), Label("et", "Tootmise konteerimise seadistus")] ManufacturingPostingSetupState? Setup,
    [Label("en", "Valued at standard cost"), Label("et", "Standardkuluga")] bool Standard,
    [Label("en", "Loss allowances"), Label("et", "Lubatud kadu")] IReadOnlyList<ProductionAllowance> Allowances,
    [Label("en", "Progress"), Label("et", "Valmidusaste")] decimal? Progress,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] Dimensions Dimensions,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup)
{
    /// <summary>The cost version of the cost sheet, or null.</summary>
    [Label("en", "Cost version"), Label("et", "Kuluversioon")]
    public string? CostVersion { get; init; }

    /// <summary>A co-product order's number of batches (M3): its allowances are per batch; null for an order of one output item.</summary>
    [Label("en", "Batches"), Label("et", "Partiide arv")]
    public decimal? Batches { get; init; }
}

/// <summary>An abnormal-loss allowance: per unit of output, plus a fixed part (setup hours), with the tolerance.</summary>
/// <param name="ComponentLineNo">The component line, or null.</param>
/// <param name="OperationNo">The operation, or null.</param>
/// <param name="PerUnit">Quantity (or hours) per unit of output, scrap included.</param>
/// <param name="Fixed">The fixed part (setup hours).</param>
/// <param name="TolerancePercent">The abnormal tolerance in percent; null means no allowance is checked.</param>
public sealed record ProductionAllowance(
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int? ComponentLineNo,
    [Label("en", "Operation"), Label("et", "Operatsioon")] int? OperationNo,
    [Label("en", "Per unit"), Label("et", "Ühiku kohta")] decimal PerUnit,
    [Label("en", "Fixed part"), Label("et", "Fikseeritud osa")] decimal Fixed,
    [Label("en", "Abnormal tolerance %"), Label("et", "Ebatavalise kao lubatud %")] decimal? TolerancePercent);

/// <summary>Where a posted production line moved stock, so the posting can be reversed exactly.</summary>
/// <param name="Line">The production posted line.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Version">The stock stream version.</param>
/// <param name="StockLine">The line within the stock movement.</param>
/// <param name="Quantity">The quantity moved (positive).</param>
/// <param name="Value">The value moved (positive).</param>
/// <param name="Bin">The bin.</param>
/// <param name="Lot">The lot.</param>
/// <param name="Serials">The serials.</param>
public sealed record ProductionStockLine(int Line, string ItemNo, string LocationCode, long Version, int StockLine, decimal Quantity, decimal Value, string? Bin, string? Lot, IReadOnlyList<string>? Serials);

/// <summary>A cost line of the production cost stream: its key, unit, element values and drivers.</summary>
/// <param name="Key">The line's key: <c>{version}:{line}</c> of its production movement row.</param>
/// <param name="Kind">The posting kind it came from.</param>
/// <param name="Unit">The unit it names, or null for the shared pool.</param>
/// <param name="Actual">Its current actual cost by element.</param>
/// <param name="Date">Its date.</param>
/// <param name="ItemNo">The component, for consumption.</param>
/// <param name="ComponentLineNo">The component line, for consumption.</param>
/// <param name="OperationNo">The operation, for time.</param>
/// <param name="Quantity">The quantity consumed (signed).</param>
/// <param name="Hours">The hours (signed).</param>
/// <param name="LabourHours">The labour hours (signed).</param>
/// <param name="Stock">The stock line a consumption took, so a notice finds it.</param>
public sealed record ProductionCostLine(
    [Label("en", "Line"), Label("et", "Rida")] string Key,
    [Label("en", "Kind"), Label("et", "Liik")] ProductionPostingKind Kind,
    [Label("en", "Unit"), Label("et", "Ühik")] ProductionUnit? Unit,
    [Label("en", "Actual cost"), Label("et", "Tegelik kulu")] CostElements Actual,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date,
    [Label("en", "Item"), Label("et", "Kaup")] string? ItemNo,
    [Label("en", "Component line"), Label("et", "Komponendi rida")] int? ComponentLineNo,
    [Label("en", "Operation"), Label("et", "Operatsioon")] int? OperationNo,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Hours"), Label("et", "Tunnid")] decimal Hours,
    [Label("en", "Labour hours"), Label("et", "Töötunnid")] decimal LabourHours,
    [Label("en", "Stock movement line"), Label("et", "Laoliikumise rida")] StockLineRef? Stock)
{
    /// <summary>The notice deltas applied to the line, with their dates (the "as of" reads of the variance settlement).</summary>
    [Label("en", "Cost changes"), Label("et", "Kulu muutused")]
    public IReadOnlyList<DatedDelta> Deltas { get; init; } = [];

    /// <summary>
    /// The key of the output line whose reversal took this line's units out of stock again; null on any other line, and on
    /// the lines written before #910, which <see cref="OutputReversals.Link"/> links.
    /// </summary>
    [Label("en", "Reverses line"), Label("et", "Tühistab rea")]
    public string? Reverses { get; init; }
}

/// <summary>A cost change of a line on a date.</summary>
/// <param name="Date">The notice's date.</param>
/// <param name="Delta">The change by element.</param>
public sealed record DatedDelta(
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date,
    [Label("en", "Change"), Label("et", "Muutus")] CostElements Delta);

/// <summary>The last movement row and notice a production cost stream processed with dates in a month: its fingerprint ≤ the month.</summary>
/// <param name="Period">The month's first day.</param>
/// <param name="Row">The last movement row version dated in the month.</param>
/// <param name="Notice">The last notice number dated in the month.</param>
public sealed record ProductionPeriodMark(
    [Label("en", "Month"), Label("et", "Kuu")] DateOnly Period,
    [Label("en", "Last movement"), Label("et", "Viimane liikumine")] long Row,
    [Label("en", "Last notice"), Label("et", "Viimane teade")] long Notice);

/// <summary>A progress report as the cost stream keeps it.</summary>
/// <param name="Date">Its date.</param>
/// <param name="Progress">The progress.</param>
public sealed record DatedProgress(
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date,
    [Label("en", "Progress"), Label("et", "Valmidusaste")] decimal Progress);

/// <summary>One variance settlement of an order.</summary>
/// <param name="Period">The month's first day.</param>
/// <param name="Fingerprint">The order's fingerprint ≤ the month's end it settled.</param>
/// <param name="Posted">What it posted, by type.</param>
/// <param name="ItemPosted">What it posted per co-product and type (erratum E37), or null.</param>
public sealed record ProductionVarianceSettlement(DateOnly Period, string Fingerprint, IReadOnlyList<VarianceAmount> Posted, IReadOnlyList<ItemVarianceAmount>? ItemPosted = null);

/// <summary>An order's variance settlements (stream <c>manufacturing.production-variance/{company}:{order}</c>).</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Settlements">The settlements, in commit order.</param>
public sealed record ProductionVarianceState(string OrderNo, IReadOnlyList<ProductionVarianceSettlement> Settlements)
{
    internal static ProductionVarianceState? Fold(ProductionVarianceState? state, Event e) => e switch
    {
        ProductionVariancesSettled s => new ProductionVarianceState(s.OrderNo, [.. state?.Settlements ?? [], new ProductionVarianceSettlement(s.Period, s.Fingerprint, s.Posted, s.ItemDeltas)]),
        _ => state,
    };

    /// <summary>What the settlements of months up to <paramref name="period"/> posted, by type.</summary>
    public IReadOnlyDictionary<VarianceType, decimal> PostedThrough(DateOnly period) =>
        Settlements.Where(s => s.Period <= period).SelectMany(s => s.Posted).GroupBy(v => v.Type).ToDictionary(g => g.Key, g => g.Sum(v => v.Amount));

    /// <summary>
    /// What the settlements of months up to <paramref name="period"/> posted per co-product and type. A settlement that
    /// posted without the split (before M3, or while the order had one active item) counts as the primary item's
    /// (<paramref name="primaryItemNo"/>), so the order keeps settling per item (errata E37, E53+).
    /// </summary>
    public IReadOnlyDictionary<(string ItemNo, VarianceType Type), decimal> PostedByItemThrough(DateOnly period, string primaryItemNo) =>
        Settlements.Where(s => s.Period <= period)
            .SelectMany(s => s.ItemPosted ?? [.. s.Posted.Select(v => new ItemVarianceAmount(primaryItemNo, v.Type, v.Amount))])
            .GroupBy(v => (v.ItemNo, v.Type))
            .ToDictionary(g => g.Key, g => g.Sum(v => v.Amount));

    /// <summary>The fingerprint of the last settlement of a month up to <paramref name="period"/>, or null.</summary>
    public string? LastFingerprint(DateOnly period) =>
        Settlements.Where(s => s.Period <= period).OrderBy(s => s.Period).LastOrDefault()?.Fingerprint;
}

/// <summary>A standard order whose fingerprint changed since its last settlement (row <c>production-variance-pending/{company}:{order}</c>).</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Pending">False once a settlement on the current fingerprint removed it.</param>
[Label("en", "Production variance status"), Label("et", "Tootmise hälbe olek")]
public sealed record ProductionVariancePendingRow(string OrderNo, bool Pending);

/// <summary>A fixed overhead rule's settlement of one month (stream <c>production-fixed-overhead/{company}:{rule}:{period}</c>, folded from <see cref="FixedOverheadSettled"/>).</summary>
/// <param name="RuleCode">The rule.</param>
/// <param name="Period">The month's first day.</param>
/// <param name="Hours">The hours settled.</param>
/// <param name="ActualFixedOverhead">F_actual.</param>
/// <param name="Absorbed">A.</param>
/// <param name="Excess">E.</param>
/// <param name="Reductions">The reductions per order.</param>
/// <param name="Count">The number of settlements of the rule and month so far (decision 96; part of the next one's id).</param>
/// <param name="Returns">The returns of the last settlement for the month's corrections (#623, decision 97).</param>
/// <param name="AbsorptionAccount">The absorption account the last settlement posted its reductions on (#651).</param>
public sealed record FixedOverheadSettlementState(string RuleCode, DateOnly Period, decimal Hours, decimal ActualFixedOverhead, decimal Absorbed, decimal Excess, IReadOnlyList<FixedOverheadReduction> Reductions, int Count = 0, IReadOnlyList<FixedOverheadReturn>? Returns = null, string? AbsorptionAccount = null)
{
    internal static FixedOverheadSettlementState? Fold(FixedOverheadSettlementState? state, Event e) => e switch
    {
        FixedOverheadSettled s => new FixedOverheadSettlementState(s.RuleCode, s.Period, s.Hours, s.ActualFixedOverhead, s.Absorbed, s.Excess, s.Reductions, (state?.Count ?? 0) + 1, s.Returns, s.AbsorptionAccount),
        _ => state,
    };
}

/// <summary>A work center's time postings in a month (row <c>production-absorption/{company}:{yyyy-MM}:{workCenter}</c>), net of reversals.</summary>
/// <param name="WorkCenterCode">The work center.</param>
/// <param name="Period">The month's first day.</param>
/// <param name="Hours">The hours.</param>
/// <param name="Labour">The labour applied.</param>
/// <param name="Machine">The machine cost applied.</param>
/// <param name="Overhead">The hour-based overhead applied.</param>
[Label("en", "Capitalised work center costs"), Label("et", "Töökeskuse kapitaliseeritud kulud")]
public sealed record WorkCenterAbsorptionRow(string WorkCenterCode, DateOnly Period, decimal Hours, decimal Labour, decimal Machine, decimal Overhead);

/// <summary>The hours and overhead a time posting absorbed on a fixed overhead rule.</summary>
/// <param name="RuleCode">The fixed rule.</param>
/// <param name="Hours">The hours.</param>
/// <param name="Amount">The overhead absorbed at the rule's rate.</param>
public sealed record FixedOverheadHours(string RuleCode, decimal Hours, decimal Amount);

/// <summary>A fixed overhead rule's hours per month and order (row <c>production-overhead-hours/{company}:{rule}:{period}</c>).</summary>
/// <param name="RuleCode">The rule.</param>
/// <param name="Period">The month's first day.</param>
/// <param name="Rate">The rate absorbed per hour.</param>
/// <param name="Orders">The hours per order (its own postings net of their reversals in the same month).</param>
/// <param name="Corrections">
/// Reversals in this month of hours posted in earlier months, per order and original month (#623, decision 97); not
/// part of the month's hours.
/// </param>
[Label("en", "Fixed overhead hours"), Label("et", "Püsiüldkulude tunnid")]
public sealed record FixedOverheadHoursRow(string RuleCode, DateOnly Period, decimal Rate, IReadOnlyList<FixedOverheadReduction> Orders, IReadOnlyList<FixedOverheadCorrection>? Corrections = null);

/// <summary>
/// An order that was ever released (record <c>production-pending/{company}:{order}</c>). Release, reopen, postings and notice
/// writers still save it, but since #809 the close finds its orders through <see cref="ProductionCloseRows"/>; the record
/// keeps a return to an earlier version possible (docs/adr/0046-production-close-rows.md).
/// </summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Open">Always true.</param>
[Label("en", "Released production order"), Label("et", "Vabastatud tootmistellimus")]
public sealed record ProductionPendingRow(string OrderNo, bool Open);

/// <summary>The production cost log of an order (stream <c>manufacturing.production-cost-log</c>): how many batches it applied.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="Batches">The batches applied.</param>
public sealed record ProductionCostLogState(string OrderNo, long Batches)
{
    internal static ProductionCostLogState? Fold(ProductionCostLogState? state, Event e) => e switch
    {
        ProductionCostApplied a => new ProductionCostLogState(a.OrderNo, (state?.Batches ?? 0) + 1),
        _ => state,
    };
}

/// <summary>The streams M2 adds to production beyond the proposed signatures.</summary>
public static class ProductionStreamsM2
{
    /// <summary>The category of fixed overhead settlements.</summary>
    public const string FixedOverheadCategory = "manufacturing.production-fixed-overhead";

    /// <summary>The category of fixed overhead hours rows.</summary>
    public const string FixedOverheadHoursCategory = "manufacturing.production-overhead-hours";

    /// <summary>The category of the orders' variance settlements.</summary>
    public const string VarianceCategory = "manufacturing.production-variance";

    /// <summary>
    /// The category of the company's variance-pending directory, retired by #809 (docs/adr/0046-production-close-rows.md): it
    /// kept every standard order ever costed. <see cref="ProductionCloseRows.UnsettledCategory"/> replaces it.
    /// </summary>
    public const string VariancePendingDirectoryCategory = "manufacturing.production-variance-pending-directory";

    /// <summary>
    /// List index over <see cref="ProductionStreams.VariancePendingCategory"/> holding only rows with
    /// <c>Pending == true</c> (#631), partitioned by company and sorted by order number so the period-end pass reads
    /// O(pending) instead of scanning settled history.
    /// </summary>
    public const string VariancePendingIndex = "manufacturing.production-variance-pending-open";

    /// <summary>The category of the company's fixed overhead hours rows directory.</summary>
    public const string FixedOverheadHoursDirectoryCategory = "manufacturing.production-overhead-hours-directory";

    /// <summary>The category of the work centers' absorption rows per month.</summary>
    public const string AbsorptionCategory = "manufacturing.production-absorption";

    /// <summary>The category of the company's orders row.</summary>
    public const string OrderDirectoryCategory = "manufacturing.production-order-directory";

    /// <summary>The category of production cost applied events.</summary>
    public const string CostLogCategory = "manufacturing.production-cost-log";

    /// <summary>A fixed overhead settlement.</summary>
    /// <param name="company">The company.</param>
    /// <param name="rule">The rule.</param>
    /// <param name="period">The month.</param>
    /// <returns>The stream.</returns>
    public static StreamId FixedOverhead(CompanyId company, string rule, DateOnly period) =>
        StreamId.For(FixedOverheadCategory, $"{company.Value:D}:{rule}:{period:yyyy-MM}");

    /// <summary>A fixed overhead hours row.</summary>
    /// <param name="company">The company.</param>
    /// <param name="rule">The rule.</param>
    /// <param name="period">The month.</param>
    /// <returns>The stream.</returns>
    public static StreamId FixedOverheadHours(CompanyId company, string rule, DateOnly period) =>
        StreamId.For(FixedOverheadHoursCategory, $"{company.Value:D}:{rule}:{period:yyyy-MM}");

    /// <summary>An order's variance settlements.</summary>
    /// <param name="company">The company.</param>
    /// <param name="orderNo">The order.</param>
    /// <returns>The stream.</returns>
    public static StreamId Variance(CompanyId company, string orderNo) => StreamId.For(VarianceCategory, $"{company.Value:D}:{orderNo}");

    /// <summary>The company's fixed overhead hours rows.</summary>
    /// <param name="company">The company.</param>
    /// <returns>The stream.</returns>
    public static StreamId FixedOverheadHoursDirectory(CompanyId company) => StreamId.For(FixedOverheadHoursDirectoryCategory, $"{company.Value:D}");

    /// <summary>A work center's absorption row of a month.</summary>
    /// <param name="company">The company.</param>
    /// <param name="period">The month.</param>
    /// <param name="workCenter">The work center.</param>
    /// <returns>The stream.</returns>
    public static StreamId Absorption(CompanyId company, DateOnly period, string workCenter) =>
        StreamId.For(AbsorptionCategory, $"{company.Value:D}:{period:yyyy-MM}:{workCenter}");

    /// <summary>The company's orders row.</summary>
    /// <param name="company">The company.</param>
    /// <returns>The stream.</returns>
    public static StreamId OrderDirectory(CompanyId company) => StreamId.For(OrderDirectoryCategory, $"{company.Value:D}");

    /// <summary>The stream production.cost-applied events go to.</summary>
    /// <param name="company">The company.</param>
    /// <param name="orderNo">The order.</param>
    /// <returns>The stream.</returns>
    public static StreamId CostLog(CompanyId company, string orderNo) => StreamId.For(CostLogCategory, $"{company.Value:D}:{orderNo}");

    /// <summary>The company of a production stream key.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The company or null.</returns>
    public static CompanyId? CompanyOf(StreamId stream)
    {
        var key = stream.Key;
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        var text = colon < 0 ? key : key[..colon];
        return Guid.TryParse(text, out var id) ? new CompanyId(id) : null;
    }

    /// <summary>The order number of an order-keyed production stream (<c>{company}:{order}</c> or <c>{company}:{order}:{version}</c>).</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The order or null.</returns>
    public static string? OrderOf(StreamId stream)
    {
        var parts = stream.Key.Split(':');
        return parts.Length >= 2 ? parts[1] : null;
    }
}

/// <summary>Element arithmetic.</summary>
internal static class Elements
{
    public static readonly CostElements Zero = new();

    public static CostElements Add(CostElements a, CostElements b) => new(
        a.Material + b.Material,
        a.MaterialOverhead + b.MaterialOverhead,
        a.Labour + b.Labour,
        a.Machine + b.Machine,
        a.ManufacturingOverhead + b.ManufacturingOverhead,
        a.Subcontracting + b.Subcontracting);

    public static CostElements Negate(CostElements a) => new(-a.Material, -a.MaterialOverhead, -a.Labour, -a.Machine, -a.ManufacturingOverhead, -a.Subcontracting);

    public static CostElements Subtract(CostElements a, CostElements b) => Add(a, Negate(b));

    public static decimal[] ToArray(CostElements a) => [a.Material, a.MaterialOverhead, a.Labour, a.Machine, a.ManufacturingOverhead, a.Subcontracting];

    public static CostElements Of(IReadOnlyList<decimal> v) => new(v[0], v[1], v[2], v[3], v[4], v[5]);

    public static CostElements Sum(IEnumerable<CostElements> all) => all.Aggregate(Zero, Add);

    public static bool IsZero(CostElements a) => ToArray(a).All(x => x == 0m);

    /// <summary>The cumulative split of <paramref name="amount"/> over the elements of <paramref name="pool"/>, the last element taking the rest.</summary>
    public static CostElements Split(decimal amount, CostElements pool, int decimals)
    {
        var parts = ToArray(pool);
        var total = parts.Sum();
        var result = new decimal[6];
        if (total == 0m)
        {
            result[0] = amount;
            return Of(result);
        }

        decimal cumulative = 0m, before = 0m;
        for (var j = 0; j < 6; j++)
        {
            cumulative += parts[j];
            var upTo = decimal.Round(amount * cumulative / total, decimals, MidpointRounding.AwayFromZero);
            result[j] = upTo - before;
            before = upTo;
        }

        return Of(result);
    }

    /// <summary>The element of <paramref name="element"/> as a function.</summary>
    public static decimal Get(CostElements a, CostElement element) => ToArray(a)[(int)element];

    public static CostElements With(CostElement element, decimal value)
    {
        var v = new decimal[6];
        v[(int)element] = value;
        return Of(v);
    }
}
