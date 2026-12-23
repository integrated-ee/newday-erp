using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// Sets the company's late-cost rule from <paramref name="ValidFrom"/> (decision 64). A new version starts after the last
/// closed period and after the latest <c>price-difference</c> or <c>landed-cost</c> row (<c>inventory.late-cost-rule-past</c>).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Rule">1 or 2.</param>
/// <param name="ValidFrom">The first day the rule applies to.</param>
[ContractName("inventory.set-late-cost-rule")]
[RequiresReason]
[Label("en", "Set the late cost rule")]
[Label("et", "Määra hilinenud kulude reegel")]
public sealed record SetLateCostRule(
    Guid CommandId,
    [Label("en", "Rule"), Label("et", "Reegel")] int Rule,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom) : Command(CommandId);

/// <summary>A late-cost rule version was set.</summary>
/// <param name="Rule">1 or 2.</param>
/// <param name="ValidFrom">The first day it applies to.</param>
[ContractName("inventory.late-cost-rule-set")]
[Label("et", "Hilinenud kulude reegel määratud")]
public sealed record LateCostRuleSet(
    [Label("en", "Rule"), Label("et", "Reegel")] int Rule,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom) : Event;

/// <summary>One version of the late-cost rule.</summary>
/// <param name="ValidFrom">The first day it applies to.</param>
/// <param name="Rule">1 or 2.</param>
public sealed record LateCostRuleVersion(DateOnly ValidFrom, int Rule);

/// <summary>The record <c>inventory-late-cost-rule/{company}</c>: its versions, oldest first; a version is never changed.</summary>
/// <param name="Versions">The versions.</param>
public sealed record LateCostRuleState(IReadOnlyList<LateCostRuleVersion> Versions)
{
    /// <summary>The rule valid on <paramref name="date"/>: the latest version from on or before it, else 1.</summary>
    /// <param name="state">The record, or null when the company never set one.</param>
    /// <param name="date">The movement's date.</param>
    /// <returns>1 or 2.</returns>
    public static int On(LateCostRuleState? state, DateOnly date) =>
        state?.Versions.LastOrDefault(v => v.ValidFrom <= date)?.Rule ?? 1;
}

/// <summary>The latest <c>price-difference</c> or <c>landed-cost</c> movement date of a company (row <c>inventory.late-cost-latest</c>).</summary>
/// <param name="Date">The latest posting date.</param>
public sealed record LateCostLatestRow(DateOnly Date);

/// <summary>The M3 inventory streams.</summary>
public static class InventoryM3Streams
{
    /// <summary>The late-cost rule record's category.</summary>
    public const string LateCostRuleCategory = "inventory.late-cost-rule";

    /// <summary>The latest late-cost movement row's category.</summary>
    public const string LateCostLatestCategory = "inventory.late-cost-latest";

    /// <summary><c>inventory-late-cost-rule/{company}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <returns>The stream.</returns>
    public static StreamId LateCostRule(CompanyId company) => StreamId.For(LateCostRuleCategory, company.Value.ToString("D", CultureInfo.InvariantCulture));

    /// <summary><c>inventory-late-cost-latest/{company}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <returns>The stream.</returns>
    public static StreamId LateCostLatest(CompanyId company) => StreamId.For(LateCostLatestCategory, company.Value.ToString("D", CultureInfo.InvariantCulture));
}

/// <summary>The late-cost rule command and folds (docs/specs/manufacturing.md section 8, MF118; decision 64). Pure.</summary>
internal static class LateCostRules
{
    public static Decision Set(SetLateCostRule c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        if (c.Rule is not (1 or 2))
        {
            return Decision.Refuse(new TypedError(
                InventoryErrors.LateCostRuleInvalid,
                $"The late cost rule is 1 or 2, not {c.Rule}.",
                "rule",
                "late-cost-rule-known",
                args: ErrorArgs.Of(("rule", c.Rule.ToString(CultureInfo.InvariantCulture)))));
        }

        var company = reads.Context.Company;
        var stream = InventoryM3Streams.LateCostRule(company);
        var state = reads.Get<LateCostRuleState>(stream);
        var closed = reads.Get<PeriodCalendar>(Periods.Calendar(company))?.Periods
            .Where(p => p.Status == PeriodStatus.Closed).Select(p => (DateOnly?)p.End).Max();
        var latest = reads.Get<LateCostLatestRow>(InventoryM3Streams.LateCostLatest(company))?.Date;
        var version = state?.Versions.Select(v => (DateOnly?)v.ValidFrom).Max();
        DateOnly? after = new[] { closed, latest }.Max();
        if ((after is { } a && c.ValidFrom <= a) || (version is { } v && c.ValidFrom <= v))
        {
            var date = new[] { after, version is { } last ? last : null }.Max()!.Value;
            return Decision.Refuse(new TypedError(
                InventoryErrors.LateCostRulePast,
                $"A late cost rule can only start after {date:yyyy-MM-dd}.",
                "validFrom",
                "late-cost-rule-after-closed-and-latest",
                args: ErrorArgs.Of(("date", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))));
        }

        return Decision.Emit(stream, new LateCostRuleSet(c.Rule, c.ValidFrom));
    }

    /// <summary>The rule record's fold.</summary>
    public static LateCostRuleState? Fold(LateCostRuleState? state, Event e) => e is LateCostRuleSet set
        ? new LateCostRuleState([.. (state?.Versions ?? []).Append(new LateCostRuleVersion(set.ValidFrom, set.Rule))])
        : state;

    /// <summary>The latest late-cost row's key: the company, for price-difference and landed-cost movements only.</summary>
    public static string? LatestKey(StreamId stream, StockMovementPosted e) =>
        e.Kind is StockMovementKind.PriceDifference or StockMovementKind.LandedCost ? InventoryStreams.CompanyOf(stream) : null;

    /// <summary>Keeps the latest date.</summary>
    public static LateCostLatestRow? Latest(LateCostLatestRow? row, StockMovementPosted e) =>
        row is not null && row.Date >= e.PostingDate ? row : new LateCostLatestRow(e.PostingDate);
}
