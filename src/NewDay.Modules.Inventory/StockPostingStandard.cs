using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// <c>standard-cost.activate</c> (docs/specs/manufacturing.md §4, MF35–MF40): makes a version's entry the item's value
/// standard and revalues every stock stream of the item to round(Q × new) with a value-only <c>standard-revaluation</c>
/// movement, one entry numbered from series <c>SV</c> against the standard revaluation account. Pure.
/// </summary>
internal static partial class StockPosting
{
    public static Decision ActivateStandard(ActivateStandardCost c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var item = InventoryRules.Item(company, c.ItemNo, reads);
        if (item is null)
        {
            return Decision.Refuse(InventoryRules.ItemNotFound(c.ItemNo, "itemNo"));
        }

        if (item.CostingMethod != CostingMethod.Standard)
        {
            return Decision.Refuse(new TypedError(
                StandardCostErrors.NotStandardItem, $"Item {item.No} is not valued at standard cost.", "itemNo", "standard-item-only", args: ErrorArgs.Of(("item", item.No))));
        }

        var version = StandardCosts.Version(company, c.VersionCode, reads);
        if (version is null)
        {
            return Decision.Refuse(StandardCostHandlers.VersionNotFound(c.VersionCode, "versionCode"));
        }

        // A version read of the standard cost stream: two activations of the item cannot both commit.
        var state = StandardCosts.State(company, item.No, reads);
        var entry = state?.Entries.FirstOrDefault(e => e.VersionCode == c.VersionCode);
        if (entry is null)
        {
            return Decision.Refuse(new TypedError(
                StandardCostErrors.EntryMissing,
                $"Item {item.No} has no entry in {c.VersionCode}.",
                "itemNo",
                "activation-needs-entry",
                new SuggestedCommand(InventoryRules.Name<SetStandardCost>(), "Set or roll up the item in the version first."),
                ErrorArgs.Of(("item", item.No), ("version", c.VersionCode))));
        }

        if (state!.ActiveVersion == c.VersionCode)
        {
            return Decision.Refuse(new TypedError(
                StandardCostErrors.AlreadyActive, $"{c.VersionCode} is already the active standard of {item.No}.", "versionCode", "activation-changes-version",
                args: ErrorArgs.Of(("item", item.No), ("version", c.VersionCode))));
        }

        if (c.PostingDate < version.EffectiveDate)
        {
            return Decision.Refuse(new TypedError(
                StandardCostErrors.BeforeEffective,
                $"The cost version is effective from {InventoryRules.Day(version.EffectiveDate)}.",
                "postingDate",
                "activation-from-effective-date",
                args: ErrorArgs.Of(("effectiveDate", InventoryRules.Day(version.EffectiveDate)))));
        }

        var errors = new List<TypedError>();
        if (InventoryRules.CheckPeriod(company, c.PostingDate, InventoryRules.Name<ActivateStandardCost>(), reads) is { } period)
        {
            errors.Add(period);
        }

        // Every location the item has moved at, from the stock directory (a value read of the item's part of it).
        var locations = reads.Use<StockDirectoryRow, string>(
            InventoryStreams.Directory(company),
            r => string.Join('\n', (r?.Entries ?? []).Where(e => e.ItemNo == item.No).Select(e => e.LocationCode).Order(StringComparer.Ordinal)));
        var streams = new List<StreamWork>();
        foreach (var location in locations.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            streams.AddRange(Streams(company, [item.No], location, c.PostingDate, reads, errors).Values);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var currency = InventoryRules.AccountingCurrency(reads) ?? default;
        var standard = entry.Elements.Total;
        var revaluations = new List<(StreamWork Stream, StandardRevaluationLine Line)>();
        foreach (var stream in streams)
        {
            var value = InventoryRules.Round(stream.Quantity * standard, currency) - stream.Value;
            if (value != 0m)
            {
                revaluations.Add((stream, new StandardRevaluationLine(stream.Location, stream.Quantity, stream.Value, value)));
            }
        }

        var stateStream = StandardCostStreams.StandardCost(company, item.No);
        if (revaluations.Count == 0)
        {
            return Decision.Emit(stateStream, new StandardCostActivated(item.No, c.VersionCode, state.ActiveVersion, c.PostingDate, null, []));
        }

        var setup = InventoryRules.Setup(company, item.ProductGroup, reads);
        var revaluationAccount = setup?.StandardRevaluationAccount;
        if (setup is null || revaluationAccount is null || setup.PurchasePriceVarianceAccount is null)
        {
            return Decision.Refuse(new TypedError(
                InventoryErrors.StandardAccountsMissing,
                $"The inventory posting setup of {item.ProductGroup} names no purchase price variance or standard revaluation account.",
                "itemNo",
                "standard-accounts-required",
                new SuggestedCommand(InventoryRules.Name<SetInventoryPostingSetup>(), "Set the standard accounts on the inventory posting setup."),
                ErrorArgs.Of(("productGroup", item.ProductGroup), ("item", item.No))));
        }

        var series = InventoryNumberSeries.For(reads, InventoryNumberSeries.StandardRevaluationKind, StandardCostNumberSeries.StandardRevaluation, InventoryRules.Name<ActivateStandardCost>(), null, c.PostingDate, null);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var journal = new JournalLines(no, c.PostingDate, currency);
            var accountName = InventoryRules.AccountName(company, revaluationAccount, reads);
            foreach (var (stream, line) in revaluations)
            {
                stream.Add(new StockMovementLine(null, null, null, null, 0m, line.Value, StockValuation.Revalue, revaluationAccount, Dimensions.None, null, null, revaluationAccount));
                journal.Inventory(setup.InventoryAccount, line.Value, new StockRef(item.No, stream.Location), item.Description);
                journal.Offset(revaluationAccount, -line.Value, Dimensions.None, accountName);
            }

            var decision = Decision.Emit(stateStream, new StandardCostActivated(item.No, c.VersionCode, state.ActiveVersion, c.PostingDate, no, [.. revaluations.Select(r => r.Line)]));
            return Finish(decision, revaluations.Select(r => r.Stream), no, StockMovementKind.StandardRevaluation, c.PostingDate, journal, []);
        });
    }
}
