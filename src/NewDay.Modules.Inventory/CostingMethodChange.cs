using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>
/// <c>item.change-costing-method</c> and its compensating <c>item.reverse-costing-method-change</c> (docs/specs/manufacturing.md,
/// "Changing the costing method", I-M6, decisions 31, 77 and 88). An average item becomes FIFO: each stock stream gets a
/// quantity-0 <c>method-change</c> movement, which costing turns into one layer at the stream's quantity and carrying value,
/// or, with <c>openingValue: fifo</c>, at its FIFO value, the difference restated against an equity account on the first
/// day of a financial year. The reversal restores average and reverses the restatement while no stream has moved since.
/// </summary>
internal static partial class StockPosting
{
    public static Decision ChangeCostingMethod(ChangeCostingMethod c, IReadContext reads)
    {
        if (Header(reads, 1) is { } refused)
        {
            return refused;
        }

        var company = reads.Context.Company;
        var item = InventoryRules.Item(company, c.ItemNo, reads);
        if (item is null)
        {
            return Decision.Refuse(InventoryRules.ItemNotFound(c.ItemNo, "itemNo"));
        }

        if (item.CostingMethod != CostingMethod.Average || c.To != CostingMethod.Fifo)
        {
            return Decision.Refuse(new TypedError(
                InventoryErrors.MethodChangeNotSupported,
                $"{item.No} is {Wire(item.CostingMethod)}; only an average item becomes FIFO.",
                "to",
                "average-to-fifo",
                args: ErrorArgs.Of(("from", Wire(item.CostingMethod)), ("to", Wire(c.To)))));
        }

        var errors = new List<TypedError>();
        if (c.OpeningValue == OpeningValueBasis.Fifo)
        {
            CheckRestatement(company, c.PostingDate, c.RestatementAccount, reads, errors);
        }

        if (InventoryRules.CheckPeriod(company, c.PostingDate, InventoryRules.Name<ChangeCostingMethod>(), reads) is { } period)
        {
            errors.Add(period);
        }

        var locations = Locations(company, item.No, reads);
        var streams = new List<(StreamWork Work, decimal Restatement, decimal Residue)>();
        foreach (var location in locations)
        {
            // Every stream of the stock directory, also one at zero stock: its pool must be settled too (review M5), and the
            // spec writes a method-change movement on each stock stream.
            var work = Streams(company, [item.No], location, c.PostingDate, reads, errors)[item.No];
            if (work.State is not { } stock)
            {
                continue;
            }

            if (CostPendingOf(company, item.No, location, stock, reads) is { } pending)
            {
                errors.Add(pending);
                continue;
            }

            if (stock.Quantity == 0m && reads.Get<CostState>(InventoryStreams.Cost(company, item.No, location)) is { PoolQuantity: 0m, PoolValue: not 0m and var residue })
            {
                // A sold-out stream whose pool still holds a late cost: settled and final, so the change restates it to the
                // adjustment account and the stream starts FIFO with no layer at 0 (review N2, erratum E19).
                streams.Add((work, 0m, -residue));
                continue;
            }

            var restatement = 0m;
            if (c.OpeningValue == OpeningValueBasis.Fifo)
            {
                var position = Position(company, item.No, location, c.PostingDate, reads);
                restatement = position.Fifo - position.Carrying;
            }

            streams.Add((work, restatement, 0m));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var series = InventoryNumberSeries.For(reads, InventoryNumberSeries.StockKind, InventoryNumberSeries.Stock, InventoryRules.Name<ChangeCostingMethod>(), null, c.PostingDate, null);
        return Decision.WithNumber(series, number => MethodChangeDecision(
            company, item, c.PostingDate, number.Value, streams, c.OpeningValue, c.RestatementAccount, reads, reversal: false)
            .AndSave(InventoryStreams.Item(company, item.No), item with { CostingMethod = CostingMethod.Fifo }));
    }

    public static Decision ReverseCostingMethodChange(ReverseCostingMethodChange c, IReadContext reads)
    {
        if (Header(reads, 1) is { } refused)
        {
            return refused;
        }

        var company = reads.Context.Company;
        var item = InventoryRules.Item(company, c.ItemNo, reads);
        if (item is null)
        {
            return Decision.Refuse(InventoryRules.ItemNotFound(c.ItemNo, "itemNo"));
        }

        var change = reads.Get<MethodChangeState>(InventoryStreams.MethodChange(company, item.No))?.Change;
        if (change is null || item.CostingMethod != CostingMethod.Fifo)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.NoMethodChange, $"{item.No} has no costing method change to reverse.", "itemNo", "reverse-a-change", args: ErrorArgs.Of(("item", item.No))));
        }

        var errors = new List<TypedError>();
        if (InventoryRules.CheckPeriod(company, c.PostingDate, InventoryRules.Name<ReverseCostingMethodChange>(), reads) is { } period)
        {
            errors.Add(period);
        }

        var streams = new List<(StreamWork Work, decimal Restatement, decimal Residue)>();
        MethodChangeLocation? late = null;
        foreach (var changed in change.Streams)
        {
            var work = Streams(company, [item.No], changed.LocationCode, c.PostingDate, reads, errors)[item.No];
            if (work.State is not { } stock || stock.Version != changed.Version)
            {
                errors.Add(new TypedError(
                    InventoryErrors.MovedSinceMethodChange,
                    $"{item.No} has moved at {changed.LocationCode} since its costing method changed.",
                    "itemNo",
                    "unmoved-since-change",
                    args: ErrorArgs.Of(("item", item.No), ("location", changed.LocationCode), ("version", changed.Version.ToString(CultureInfo.InvariantCulture)))));
                continue;
            }

            if (CostPendingOf(company, item.No, changed.LocationCode, stock, reads) is { } pending)
            {
                errors.Add(pending);
                continue;
            }

            if (late is null && reads.Get<CostLineState>(InventoryM2Streams.CostLine(company, item.No, changed.LocationCode, changed.Version, 1))?.SinceChange is not null)
            {
                late = changed;
            }

            // The residue (the pool value) comes back: minus the method-change line's value, which is −P whatever sign the
            // event's residue had (an M2 event carried −P; review minor 1). If the movement row is absent, preserve the
            // recorded residue's sign rather than assuming positive (#528).
            var residue = changed.Residue == 0m
                ? 0m
                : reads.Get<StockMovementRow>(InventoryStreams.Movement(company, item.No, changed.LocationCode, changed.Version)) is { Lines.Count: > 0 } row
                    ? -row.Lines[0].Value
                    : changed.Residue;
            streams.Add((work, -changed.Restatement, residue));
        }

        if (late is not null && !errors.Exists(e => e.Code == InventoryErrors.MovedSinceMethodChange))
        {
            // A notice brought it a late cost for goods of before the change; no movement of the item shows it (#932).
            errors.Add(new TypedError(
                InventoryErrors.MovedSinceMethodChange,
                $"{item.No} got a late cost at {late.LocationCode} since its costing method changed.",
                "itemNo",
                "unmoved-since-change",
                args: ErrorArgs.Of(("item", item.No), ("location", late.LocationCode), ("version", late.Version.ToString(CultureInfo.InvariantCulture)))));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var series = InventoryNumberSeries.For(reads, InventoryNumberSeries.StockKind, InventoryNumberSeries.Stock, InventoryRules.Name<ReverseCostingMethodChange>(), null, c.PostingDate, null);
        return Decision.WithNumber(series, number => MethodChangeDecision(
            company, item, c.PostingDate, number.Value, streams, change.OpeningValue, change.RestatementAccount, reads, reversal: true)
            .AndSave(InventoryStreams.Item(company, item.No), item with { CostingMethod = CostingMethod.Average }));
    }

    /// <summary>The movements, the restatement entry and the change event of a method change or its reversal.</summary>
    private static Decision MethodChangeDecision(
        CompanyId company, ItemState item, DateOnly date, string no, IReadOnlyList<(StreamWork Work, decimal Restatement, decimal Residue)> streams, OpeningValueBasis opening, string? account, IReadContext reads, bool reversal)
    {
        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        var journal = new JournalLines(no, date, currency);
        var written = new List<MethodChangeLocation>();
        var decision = Decision.Emit(
            InventoryStreams.MethodChange(company, item.No),
            new CostingMethodChanged(item.No, reversal ? CostingMethod.Fifo : CostingMethod.Average, reversal ? CostingMethod.Average : CostingMethod.Fifo, date, opening, no)
            {
                RestatementAccount = account,
                Streams = [.. streams.Select(s => new MethodChangeLocation(s.Work.Location, s.Work.Version, reversal ? -s.Restatement : s.Restatement) { Residue = reversal ? s.Residue : -s.Residue })],
            });
        foreach (var (work, restatement, residue) in streams)
        {
            var setup = InventoryRules.Setup(company, item.ProductGroup, reads);
            if (residue != 0m)
            {
                // The residue of a sold-out pool goes to (or, reversed, comes back from) the adjustment account (review N2).
                var adjustment = setup?.AdjustmentAccount;
                work.Add(new StockMovementLine(null, null, null, null, 0m, residue, StockValuation.MethodChange, adjustment, null, null));
                decision = decision.AndEmit(work.Stream, new StockMovementPosted(work.Item, work.Location, no, StockMovementKind.MethodChange, date, work.Version, false, false, work.Lines)
                {
                    Specific = work.Specific,
                    LengthIsQuantity = work.LengthIsQuantity,
                });
                if (setup is not null)
                {
                    journal.Inventory(setup.InventoryAccount, residue, new StockRef(item.No, work.Location), item.Description);
                    journal.Offset(setup.AdjustmentAccount, -residue, Dimensions.None, InventoryRules.AccountName(company, setup.AdjustmentAccount, reads));
                }

                continue;
            }

            work.Add(new StockMovementLine(null, null, null, null, 0m, restatement, StockValuation.MethodChange, restatement == 0m ? null : account, null, null));
            decision = decision.AndEmit(work.Stream, new StockMovementPosted(work.Item, work.Location, no, StockMovementKind.MethodChange, date, work.Version, false, false, work.Lines)
            {
                Specific = work.Specific,
                LengthIsQuantity = work.LengthIsQuantity,
            });
            written.Add(new MethodChangeLocation(work.Location, work.Version, restatement));
            if (restatement != 0m && setup is not null)
            {
                journal.Inventory(setup.InventoryAccount, restatement, new StockRef(item.No, work.Location), item.Description);
                journal.Offset(account!, -restatement, Dimensions.None, InventoryRules.AccountName(company, account!, reads));
            }
        }

        return journal.Build() is { } entry ? decision.AndPost(entry) : decision;
    }

    /// <summary>The restatement's date (the first day of a financial year) and account (equity, open for posting).</summary>
    private static void CheckRestatement(CompanyId company, DateOnly date, string? account, IReadContext reads, List<TypedError> errors)
    {
        var start = reads.Use<CompanyState, DateOnly?>(FinanceStreams.Company(company), s => s?.FiscalYearStart);
        if (start is { } first && (date.Month != first.Month || date.Day != first.Day))
        {
            var next = new DateOnly(date.Year, first.Month, first.Day);
            if (next < date)
            {
                next = next.AddYears(1);
            }

            errors.Add(new TypedError(
                InventoryErrors.RestatementDateInvalid,
                $"A restatement is dated on the first day of a financial year, e.g. {InventoryRules.Day(next)}, not {InventoryRules.Day(date)}.",
                "postingDate",
                "restatement-on-year-start",
                args: ErrorArgs.Of(("date", InventoryRules.Day(date)), ("yearStart", InventoryRules.Day(next)))));
        }

        if (string.IsNullOrWhiteSpace(account))
        {
            errors.Add(new TypedError(InventoryErrors.RestatementAccountRequired, "Give the equity account the restatement posts against.", "restatementAccount", "restatement-account-given"));
            return;
        }

        var valid = FinanceCodes.IsValid(account)
            && reads.Use<AccountState, bool>(FinanceStreams.Account(company, account), a => a is { Category: AccountCategory.Equity, Blocked: false, DirectPosting: true });
        if (!valid)
        {
            errors.Add(new TypedError(
                InventoryErrors.RestatementAccountInvalid,
                $"Account {account} is not an equity account open for posting.",
                "restatementAccount",
                "restatement-account-equity",
                args: ErrorArgs.Of(("account", account))));
        }
    }

    /// <summary>
    /// The cost pending refusal of a stream: a movement after the cost position, a forwarding or a notice not yet applied
    /// (the change needs a settled pool; review M5). A nonzero pool at quantity 0 is settled: the change restates it (N2).
    /// </summary>
    private static TypedError? CostPendingOf(CompanyId company, string item, string location, StockState stock, IReadContext reads)
    {
        var cost = reads.Get<CostState>(InventoryStreams.Cost(company, item, location));
        var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, InventoryM2Streams.StockTarget(item, location)));
        if ((cost?.Position ?? 0) >= stock.Version && cost?.Forwarding is not { Count: > 0 }
            && (inbox is null || inbox.Applied >= inbox.Counter))
        {
            return null;
        }

        return new TypedError(
            InventoryErrors.CostPending,
            $"{item} at {location} has cost pending; run cost adjustment first.",
            "itemNo",
            "settled-pool",
            new SuggestedCommand(InventoryRules.Name<AdjustCost>(), "Adjust the cost of the item first."),
            ErrorArgs.Of(("item", item), ("location", location), ("version", ((cost?.Position ?? 0) + 1).ToString(CultureInfo.InvariantCulture))));
    }

    /// <summary>The locations where the item has a stock stream, from the stock directory.</summary>
    private static string[] Locations(CompanyId company, string item, IReadContext reads) =>
        reads.Use<StockDirectoryRow, string>(
            InventoryStreams.Directory(company),
            d => string.Join('\n', (d?.Entries ?? []).Where(e => e.ItemNo == item).Select(e => e.LocationCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)))
        .Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The position of a stream at a date, read in a command (see <see cref="MethodChangeValues"/>).</summary>
    private static MethodChangeValues.Values Position(CompanyId company, string item, string location, DateOnly date, IReadContext reads) =>
        MethodChangeValues.At(company, item, location, date, InventoryRules.AccountingCurrency(reads)?.Decimals ?? 2, stream => new ValueTask<object?>(Load(stream, reads))).AsTask().GetAwaiter().GetResult();

    private static object? Load(StreamId stream, IReadContext reads) => stream.Category switch
    {
        InventoryStreams.StockCategory => reads.Get<StockState>(stream),
        InventoryStreams.CostCategory => reads.Get<CostState>(stream),
        InventoryStreams.MovementCategory => reads.Get<StockMovementRow>(stream),
        InventoryStreams.CostMovementCategory => reads.Get<CostMovementRow>(stream),
        InventoryM2Streams.CostLineCategory => reads.Get<CostLineState>(stream),
        _ => null,
    };

    private static string Wire(CostingMethod method) => method switch
    {
        CostingMethod.Fifo => "fifo",
        CostingMethod.Average => "average",
        CostingMethod.Specific => "specific",
        _ => "standard",
    };
}

/// <summary>
/// The quantity, carrying amount and FIFO value of a stock stream at a date (manufacturing I-M6, decision 88): the
/// carrying amount is the actual cost on hand; the FIFO value is the latest inbound lines covering the quantity on hand
/// at their current values (a line's actual cost and the price differences that revalued it).
/// </summary>
internal static class MethodChangeValues
{
    public sealed record Values(decimal Quantity, decimal Carrying, decimal Fifo);

    public static async ValueTask<Values> At(CompanyId company, string item, string location, DateOnly date, int decimals, Func<StreamId, ValueTask<object?>> get)
    {
        var stock = await get(InventoryStreams.Stock(company, item, location)).ConfigureAwait(false) as StockState;
        if (stock is null)
        {
            return new Values(0m, 0m, 0m);
        }

        var rows = new List<StockMovementRow>();
        for (var version = 1L; version <= stock.Version; version++)
        {
            if (await get(InventoryStreams.Movement(company, item, location, version)).ConfigureAwait(false) is StockMovementRow row && row.PostingDate <= date)
            {
                rows.Add(row);
            }
        }

        // Each line's actual cost, signed as its quantity (a value-only line as its value).
        var actuals = new Dictionary<(long Version, int Line), decimal>();
        foreach (var row in rows)
        {
            for (var i = 0; i < row.Lines.Count; i++)
            {
                var line = row.Lines[i];
                var costed = await get(InventoryStreams.CostMovement(company, item, location, row.Version, i + 1)).ConfigureAwait(false) as CostMovementRow;
                var current = await get(InventoryM2Streams.CostLine(company, item, location, row.Version, i + 1)).ConfigureAwait(false) as CostLineState;
                var magnitude = current?.Actual.Total ?? costed?.Actual ?? Math.Abs(line.Value);
                actuals[(row.Version, i + 1)] = line.Quantity == 0m ? costed?.Actual ?? line.Value : Math.Sign(line.Quantity) * magnitude;
            }
        }

        decimal quantity, carrying;
        if (date >= stock.LastDate)
        {
            var cost = await get(InventoryStreams.Cost(company, item, location)).ConfigureAwait(false) as CostState;
            quantity = stock.Quantity;
            carrying = stock.Value + (cost?.AdjustmentTotal ?? 0m);
        }
        else
        {
            quantity = rows.SelectMany(r => r.Lines).Sum(l => l.Quantity);
            carrying = actuals.Values.Sum();
        }

        // The inbound lines' current values: a price difference (revalue) adds to the line it names.
        var values = new Dictionary<(long Version, int Line), decimal>(actuals);
        foreach (var row in rows)
        {
            for (var i = 0; i < row.Lines.Count; i++)
            {
                if (row.Lines[i] is { Valuation: StockValuation.Revalue, Paired: { } paired } && paired.ItemNo == item && paired.LocationCode == location
                    && values.ContainsKey((paired.Version, paired.Line)))
                {
                    values[(paired.Version, paired.Line)] += actuals[(row.Version, i + 1)];
                }
            }
        }

        var left = quantity;
        var fifo = 0m;
        foreach (var row in Enumerable.Reverse(rows))
        {
            for (var i = row.Lines.Count - 1; i >= 0 && left > 0m; i--)
            {
                var line = row.Lines[i];
                if (line.Quantity <= 0m || line.Valuation is not (StockValuation.Stated or StockValuation.Follows))
                {
                    continue;
                }

                var take = Math.Min(left, line.Quantity);
                var value = values[(row.Version, i + 1)];
                fifo += take == line.Quantity ? value : decimal.Round(value * take / line.Quantity, decimals, MidpointRounding.AwayFromZero);
                left -= take;
            }
        }

        return new Values(quantity, carrying, fifo);
    }
}
