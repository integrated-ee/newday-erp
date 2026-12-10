using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// <c>cost.settle-cycle</c> (docs/specs/manufacturing.md, "Cyclic production (M3b)"): solves a cycle's member streams'
/// periodic unit costs exactly, rounds once in the fixed order and posts the differences from the lines' current values in
/// a <c>CA</c> entry dated the period's last day, at most 1,000 line changes per run. Pure.
/// </summary>
internal static class CycleSettlement
{
    /// <summary>The most line changes one run posts (decision 67).</summary>
    public const int PageSize = 1000;

    /// <summary>The key prefix of the cost lines a fallback's cost difference adds to an order.</summary>
    public const string DifferenceKeyPrefix = "cyc";

    private static string Name => ContractNameAttribute.Of(typeof(SettleCostCycle))!;

    /// <summary>The state of a cycle in a period, as the reads, the close blocker and the worker see it.</summary>
    internal sealed record Status(ProductionCycle Cycle, string Period, CycleSystem System, CostCycleState? Settlement, CycleStatus Value, string Fingerprint, CycleBasis Basis);

    public static Decision Settle(SettleCostCycle c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var start = CycleMembers.MonthStart(c.Period);
        var period = CycleMembers.Period(start);
        var end = start.AddMonths(1).AddDays(-1);
        if (string.IsNullOrWhiteSpace(c.CycleKey) || CycleMembers.CycleOf(company, c.CycleKey, reads) is not { } cycle || cycle.Key != c.CycleKey)
        {
            return Decision.Refuse(new TypedError(
                CycleErrors.NotFound,
                $"There is no production cycle {c.CycleKey}.",
                "cycleKey",
                "cycle-exists",
                // The spec's table names the read cost.cycles; a suggestion must be a command on the surfaces (N9),
                // so the refusal carries none and its next step points to the read in words.
                null,
                ErrorArgs.Of(("cycle", c.CycleKey ?? ""))));
        }

        var calendar = reads.Get<PeriodCalendar>(Periods.Calendar(company));
        var verdict = PeriodCalendar.Check(calendar, end, Name);
        if (!verdict.Allowed)
        {
            return Decision.Refuse(PeriodRefusals.Of(end, verdict, reads.PeriodOpenerCommand));
        }

        if (Cycles.HistoryTooLong(cycle, start, calendar))
        {
            return Decision.Refuse(HistoryTooLong(period));
        }

        var settlement = reads.Get<CostCycleState>(InventoryM3bStreams.CostCycle(company, cycle.Key, period));
        var fallback = c.UseFixedValues ?? settlement?.Basis == CycleBasis.Fixed;
        var earlier = Unsettled(company, cycle, start, calendar, reads);
        if (!fallback && earlier is { } before)
        {
            return Decision.Refuse(PreviousUnsettled(before));
        }

        var system = CycleSystem.Build(company, cycle, start, reads);
        if (system.Pending is { } pending)
        {
            return Decision.Refuse(new TypedError(
                CycleErrors.Pending,
                $"The costs of {pending.Stream} are not adjusted through {CycleMembers.Period(start)} yet.",
                "cycleKey",
                "cycle-caught-up",
                new SuggestedCommand(pending.Command, $"Adjust the costs of {pending.Stream} first."),
                ErrorArgs.Of(("stream", pending.Stream))));
        }

        var basis = fallback ? CycleBasis.Fixed : CycleBasis.Solved;
        var fingerprint = system.Fingerprint(basis);
        if (settlement is not null && settlement.Fingerprint == fingerprint && settlement.Cursor is null)
        {
            return Decision.Refuse(new TypedError(CycleErrors.UpToDate, $"The cycle {cycle.Key} is settled for {period} on its current inputs.", null, "cycle-inputs-changed"));
        }

        // Solve once per fingerprint; a page left continues with the stored fractions.
        Rational?[] c_;
        CycleFixedReason? reason = null;
        var floored = new bool[system.Streams.Count];
        Func<CycleSystem.OutputInput, Rational?>? fixedValue = null;
        Dictionary<CycleSystem.OutputInput, decimal>? fixedCents = null;
        if (fallback)
        {
            var (values, missing) = FixedValues(company, system, reads);
            if (missing is { } m)
            {
                return Decision.Refuse(new TypedError(
                    CycleErrors.FixedValueMissing,
                    $"{m.Item} at {m.Location} has no settled or provisional unit cost to value its cycle outputs with.",
                    "cycleKey",
                    "cycle-output-fixed-value",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(SaveBomVersion))!, "Give the BOM output a provisionalUnitCost."),
                    ErrorArgs.Of(("item", m.Item), ("location", m.Location))));
            }

            fixedCents = values;
            fixedValue = o => values.TryGetValue(o, out var v) ? Rational.Of(v) : null;
        }

        if (settlement is not null && settlement.Fingerprint == fingerprint && settlement.Cursor is not null)
        {
            c_ = [.. system.Streams.Select(s => settlement.Solution.FirstOrDefault(x => x.ItemNo == s.ItemNo && x.LocationCode == s.LocationCode) is { } x ? (Rational?)Rational.Parse(x.UnitCostFraction) : null)];
            reason = settlement.FixedReason;
            if (fallback)
            {
                for (var i = 0; i < system.Streams.Count; i++)
                {
                    floored[i] = !system.Streams[i].Dropped && c_[i] is { IsZero: true } && reads.Get<CostCycleStreamState>(InventoryM3bStreams.CostCycleStream(company, system.Streams[i].ItemNo, system.Streams[i].LocationCode, period))?.Floored == true;
                }
            }
        }
        else
        {
            var solved = Solve(system, null);
            if (!fallback)
            {
                if (solved is null)
                {
                    return Decision.Refuse(Singular(cycle, period));
                }

                if (FirstNegative(system, solved) is { } negative)
                {
                    return Decision.Refuse(Negative(system.Streams[negative], solved[negative]!.Value));
                }

                c_ = solved;
            }
            else
            {
                reason = solved is null ? CycleFixedReason.Singular
                    : FirstNegative(system, solved) is not null ? CycleFixedReason.Negative
                    : earlier is not null ? CycleFixedReason.Previous
                    : CycleFixedReason.Requested;
                var floor = new HashSet<int>();
                while (true)
                {
                    var x = Solve(system, fixedValue, floor) ?? throw new InvalidOperationException("The fallback's system is an M-matrix and always has one solution.");
                    var more = Enumerable.Range(0, system.Streams.Count).Where(i => !floor.Contains(i) && x[i] is { } v && v.Sign < 0).ToArray();
                    if (more.Length == 0)
                    {
                        c_ = x;
                        break;
                    }

                    floor.UnionWith(more);
                }

                foreach (var i in floor)
                {
                    floored[i] = true;
                }
            }
        }

        var plan = Plan(company, system, c_, floored, fixedCents, period, reads);
        // The changes are planned against the lines' current values, so the lines an earlier page posted plan no change and
        // the next page starts at the first change left; the cursor counts the line changes posted so far.
        var cursor = settlement is not null && settlement.Fingerprint == fingerprint ? (int)(settlement.Cursor ?? 0) : 0;
        var page = plan.Changes.Take(PageSize).ToList();
        var next = page.Count < plan.Changes.Count ? (long?)(cursor + page.Count) : null;
        var solution = system.Streams.Where(s => !s.Dropped && c_[s.Index] is not null)
            .Select(s => new CostCycleSolution(s.ItemNo, s.LocationCode, c_[s.Index]!.Value.ToString(), c_[s.Index]!.Value.Round(6))).ToList();

        Decision Finish(string? no)
        {
            var state = new CostCycleState(cycle.Key, period, cycle.Members, basis, fallback ? reason : null, fingerprint, solution, next,
                [.. settlement?.Entries ?? [], .. no is null ? Array.Empty<string>() : [no]]);
            var decision = Decision.Save(InventoryM3bStreams.CostCycle(company, cycle.Key, period), state)
                .AndEmit(CycleSettlementStreams.Log(company, cycle.Key), new CostCycleSettled(cycle.Key, start, cycle.Members, basis, fallback ? reason : null, fingerprint, solution, next, no) { Equations = cursor == 0 ? Equations(system) : [] });
            // The stream rows (with the rests posted) are saved with the last page, which posts the rests.
            foreach (var row in next is null ? plan.Rows : [])
            {
                decision = decision.AndSave(InventoryM3bStreams.CostCycleStream(company, row.ItemNo, row.LocationCode, period), row);
            }

            return Post(company, system, page, next is null, no, end, decision, reads);
        }

        return page.Count == 0 && !(next is null && NeedsRetake(company, system, reads))
            ? Finish(null)
            : Decision.WithNumber(
                InventoryNumberSeries.For(reads, InventoryNumberSeries.CostAdjustmentKind, InventoryNumberSeries.CostAdjustment, ManufacturingRules.Name<SettleCostCycle>(), c.Period, end, null),
                number => Finish(number.Value));
    }

    /// <summary>The system's equations as text, for explain: the member streams', then the cycle order outputs'.</summary>
    internal static IReadOnlyList<CostCycleEquation> Equations(CycleSystem system)
    {
        var equations = new List<CostCycleEquation>();
        foreach (var stream in system.Streams.Where(s => !s.Dropped))
        {
            equations.Add(new CostCycleEquation(stream.ItemNo, stream.LocationCode, null, stream.Quantity, StreamTerms(system, stream)));
        }

        foreach (var order in system.Orders)
        {
            foreach (var output in order.Sharing.Concat(order.Returned).Where(o => o.IsCycle && o.Stream is not null))
            {
                var stream = system.Streams[output.Stream!.Value];
                equations.Add(new CostCycleEquation(stream.ItemNo, stream.LocationCode, order.OrderNo, output.Cost.Quantity, output.Value.Text(system.Streams, system.Decimals)));
            }
        }

        return equations;
    }

    /// <summary>A stream's known value and terms as text.</summary>
    internal static string StreamTerms(CycleSystem system, CycleSystem.StreamInput stream) =>
        string.Join("; ", new[] { stream.Known.Round(system.Decimals).ToString("0.00", CultureInfo.InvariantCulture) }.Concat(stream.TermTexts));

    // --- preconditions ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The earliest open period before <paramref name="start"/>, after the last closed one and not before the cycle's
    /// <c>formedOn</c>, with cycle activity whose settlement is missing, stale or has a page left; null when none.
    /// </summary>
    internal static string? Unsettled(CompanyId company, ProductionCycle cycle, DateOnly start, PeriodCalendar? calendar, IReadContext reads)
    {
        var formed = CycleMembers.MonthStart(cycle.FormedOn);
        var months = new List<DateOnly>();
        for (var month = start.AddMonths(-1); month >= formed; month = month.AddMonths(-1))
        {
            // A longer history is refused cost.cycle-history-too-long before this is asked (E79).
            if (calendar?.Find(month) is { Status: PeriodStatus.Closed } || months.Count >= Cycles.MaxMonths)
            {
                break;
            }

            months.Add(month);
        }

        foreach (var month in Enumerable.Reverse(months))
        {
            var status = StatusOf(company, cycle, month, reads);
            if (status.System.Activity && status.Value is not CycleStatus.Settled)
            {
                return status.Period;
            }
        }

        return null;
    }

    /// <summary>A cycle's status in a period: settled, stale, not run, singular, negative, previous or posting.</summary>
    internal static Status StatusOf(CompanyId company, ProductionCycle cycle, DateOnly start, IReadContext reads, bool checkPrevious = false)
    {
        var period = CycleMembers.Period(start);
        var system = CycleSystem.Build(company, cycle, start, reads);
        var settlement = reads.Get<CostCycleState>(InventoryM3bStreams.CostCycle(company, cycle.Key, period));
        var basis = settlement?.Basis ?? CycleBasis.Solved;
        var fingerprint = system.Fingerprint(basis);
        CycleStatus value;
        if (settlement is not null && settlement.Fingerprint == fingerprint)
        {
            value = settlement.Cursor is not null ? CycleStatus.Posting : CycleStatus.Settled;
        }
        else if (settlement is not null)
        {
            value = CycleStatus.Stale;
        }
        else
        {
            value = CycleStatus.NotRun;
            var calendar = reads.Get<PeriodCalendar>(Periods.Calendar(company));
            if (checkPrevious && (Cycles.HistoryTooLong(cycle, start, calendar) || Unsettled(company, cycle, start, calendar, reads) is not null))
            {
                value = CycleStatus.Previous;
            }
            else if (system.Pending is null)
            {
                var solved = Solve(system, null);
                value = solved is null ? CycleStatus.Singular : FirstNegative(system, solved) is not null ? CycleStatus.Negative : CycleStatus.NotRun;
            }
        }

        return new Status(cycle, period, system, settlement, value, fingerprint, basis);
    }

    internal static TypedError PreviousUnsettled(string period) => new(
        CycleErrors.PreviousUnsettled,
        $"Settle the cycle for {period} first.",
        "period",
        "earlier-periods-settled",
        new SuggestedCommand(Name, $"Settle the cycle for {period}."),
        ErrorArgs.Of(("period", period)));

    internal static TypedError HistoryTooLong(string period) => new(
        CycleErrors.HistoryTooLong,
        $"The cycle has more than {Cycles.MaxMonths} open periods before {period}; settle and close the earlier periods first.",
        "period",
        "cycle-history-bounded",
        null,
        ErrorArgs.Of(("months", Cycles.MaxMonths.ToString(CultureInfo.InvariantCulture)), ("period", period)));

    internal static TypedError Singular(ProductionCycle cycle, string period) => new(
        CycleErrors.Singular,
        $"The costs of the cycle {string.Join(", ", cycle.Members)} have no single solution for {period}: no cost leaves the cycle.",
        "cycleKey",
        "cycle-solvable",
        new SuggestedCommand(Name, "Settle the cycle with useFixedValues: true."),
        ErrorArgs.Of(("items", string.Join(",", cycle.Members)), ("period", period)));

    private static TypedError Negative(CycleSystem.StreamInput stream, Rational unitCost)
    {
        var text = unitCost.Round(6).ToString("0.000000", CultureInfo.InvariantCulture);
        return new TypedError(
            CycleErrors.NegativeCost,
            $"The unit cost of {stream.ItemNo} at {stream.LocationCode} would be negative ({text}).",
            "cycleKey",
            "cycle-cost-non-negative",
            new SuggestedCommand(Name, "Settle the cycle with useFixedValues: true."),
            ErrorArgs.Of(("item", stream.ItemNo), ("location", stream.LocationCode), ("unitCost", text)));
    }

    // --- solving ------------------------------------------------------------------------------------------------------------

    /// <summary>Solves the system (with fixed values: the fallback; floored streams at 0); null when singular.</summary>
    internal static Rational?[]? Solve(CycleSystem system, Func<CycleSystem.OutputInput, Rational?>? fixedValue, IReadOnlySet<int>? floor = null)
    {
        var (unknowns, m, k) = system.Matrix(fixedValue);
        var c = new Rational?[system.Streams.Count];
        if (floor is { Count: > 0 })
        {
            // A floored stream is 0 and its equation is removed.
            var keep = Enumerable.Range(0, unknowns.Length).Where(i => !floor.Contains(unknowns[i])).ToArray();
            var m2 = new Rational[keep.Length, keep.Length];
            var k2 = new Rational[keep.Length];
            for (var i = 0; i < keep.Length; i++)
            {
                k2[i] = k[keep[i]];
                for (var j = 0; j < keep.Length; j++)
                {
                    m2[i, j] = m[keep[i], keep[j]];
                }
            }

            var x2 = Rational.Solve(m2, k2);
            if (x2 is null)
            {
                return null;
            }

            foreach (var f in floor)
            {
                c[f] = Rational.Zero;
            }

            for (var i = 0; i < keep.Length; i++)
            {
                c[unknowns[keep[i]]] = x2[i];
            }

            return c;
        }

        var x = Rational.Solve(m, k);
        if (x is null)
        {
            return null;
        }

        for (var i = 0; i < unknowns.Length; i++)
        {
            c[unknowns[i]] = x[i];
        }

        return c;
    }

    internal static int? FirstNegative(CycleSystem system, Rational?[] c)
    {
        foreach (var stream in system.Streams)
        {
            if (c[stream.Index] is { } v && v.Sign < 0)
            {
                return stream.Index;
            }
        }

        return null;
    }

    /// <summary>The fallback's value of every cycle output (returned included): the stream's last settled unit cost, else the provisional unit cost.</summary>
    private static (Dictionary<CycleSystem.OutputInput, decimal> Values, (string Item, string Location)? Missing) FixedValues(CompanyId company, CycleSystem system, IReadContext reads)
    {
        var values = new Dictionary<CycleSystem.OutputInput, decimal>();
        foreach (var order in system.Orders)
        {
            foreach (var output in order.Returned.Concat(order.Sharing).Where(o => o.IsCycle))
            {
                var location = output.Cost.Stock?.LocationCode ?? "";
                var unit = CycleMembers.LastSettledUnitCost(company, output.Cost.ItemNo, location, system.Start, reads)
                    ?? order.State.Detail?.Outputs.FirstOrDefault(o => o.ItemNo == output.Cost.ItemNo)?.ProvisionalUnitCost;
                if (unit is not { } u)
                {
                    return (values, (output.Cost.ItemNo, location));
                }

                values[output] = ManufacturingRules.Round(output.Cost.Quantity * u, system.Decimals);
            }
        }

        return (values, null);
    }

    // --- rounding -------------------------------------------------------------------------------------------------------------

    /// <summary>One change in the rounding order: a member stream line's, a stream's rest, or an order's cost difference.</summary>
    internal sealed record Change(int? Stream, CycleSystem.LineInput? Line, CycleSystem.OrderInput? Order, decimal Delta, bool Rest);

    internal sealed record PlanResult(List<Change> Changes, List<CostCycleStreamState> Rows, Dictionary<(int, long, int), decimal> Targets);

    /// <summary>Rounds once, in the fixed order (outbound lines, then the cycle orders, then each stream's closing), and lists the changes.</summary>
    internal static PlanResult Plan(CompanyId company, CycleSystem system, Rational?[] c, bool[] floored, Dictionary<CycleSystem.OutputInput, decimal>? fixedCents, string period, IReadContext reads)
    {
        var decimals = system.Decimals;
        var targets = new Dictionary<(int, long, int), decimal>();
        decimal Target(int stream, CycleSystem.LineInput line) => targets.TryGetValue((stream, line.Version, line.LineNo), out var t) ? t : line.Current;

        // 1. Outbound lines, cumulatively per stream.
        foreach (var stream in system.Streams)
        {
            if (c[stream.Index] is not { } unit)
            {
                continue;
            }

            var cumulative = 0m;
            var before = 0m;
            foreach (var line in stream.Lines.Where(l => l.Role == CycleSystem.Role.Outbound).OrderBy(l => l.Date).ThenBy(l => l.Version).ThenBy(l => l.LineNo))
            {
                cumulative += line.Quantity;
                var upTo = (unit * Rational.Of(cumulative)).Round(decimals);
                targets[(stream.Index, line.Version, line.LineNo)] = upTo - before;
                before = upTo;
            }

            foreach (var line in stream.Lines.Where(l => l.Role == CycleSystem.Role.Charge))
            {
                targets[(stream.Index, line.Version, line.LineNo)] = line.Line.Difference ?? line.Current;
            }
        }

        // Transfer-in and follows lines take their source line's cents.
        foreach (var stream in system.Streams)
        {
            foreach (var line in stream.Lines.Where(l => l.Role == CycleSystem.Role.Member))
            {
                var source = system.Streams[line.Source!.Value];
                var sourceLine = source.Lines.FirstOrDefault(l => l.Version == line.SourceLine!.Version && l.LineNo == line.SourceLine.Line);
                targets[(stream.Index, line.Version, line.LineNo)] = sourceLine is not null && sourceLine.Quantity == line.Quantity
                    ? Target(source.Index, sourceLine)
                    : ((c[source.Index] ?? Rational.Zero) * Rational.Of(line.Quantity)).Round(decimals);
            }
        }

        // 2. The cycle orders, in order no. order.
        var differences = new List<Change>();
        var outputs = new Dictionary<CycleSystem.OutputInput, decimal>();
        foreach (var order in system.Orders)
        {
            decimal LineValue((ProductionCostLine Line, decimal Value, int? Stream) l)
            {
                if (l.Stream is { } s && l.Line.Stock is { } stock
                    && system.Streams[s].Lines.FirstOrDefault(x => x.Version == stock.Version && x.LineNo == stock.Line) is { } stockLine)
                {
                    var target = Target(s, stockLine);
                    return l.Line.Quantity < 0m || stockLine.Line.Valuation is StockValuation.Follows or StockValuation.Stated ? -target : target;
                }

                return l.Value;
            }

            var pool = order.Lines.Sum(LineValue) - order.Subtracted;
            foreach (var group in order.Returned.GroupBy(r => r.Component!, StringComparer.Ordinal))
            {
                var value = order.Lines.Where(l => l.Line.Kind == ProductionPostingKind.Consumption && l.Line.ItemNo == group.Key).Sum(LineValue);
                var given = group.First().ReturnedValueBefore;
                var cumulative = group.First().ReturnedBefore;
                foreach (var output in group)
                {
                    cumulative += output.Cost.Quantity;
                    decimal cents;
                    if (fixedCents is not null && output.IsCycle)
                    {
                        cents = fixedCents[output];
                    }
                    else
                    {
                        var q = output.ComponentQuantity;
                        cents = q == 0m ? 0m : (Rational.Of(cumulative) * Rational.Of(value) / Rational.Of(q)).Round(decimals) - given;
                    }

                    given += cents;
                    outputs[output] = cents;
                    pool -= cents;
                }
            }

            var shared = 0m;
            var sCum = Rational.Zero;
            var before = 0m;
            foreach (var output in order.Sharing)
            {
                sCum += Rational.Of(output.Cost.Quantity * output.Weight);
                var upTo = order.Denominator.IsZero ? 0m : (Rational.Of(pool) * sCum / order.Denominator).Round(decimals);
                var share = upTo - before;
                before = upTo;
                if (output.IsCycle)
                {
                    var cents = fixedCents is not null ? fixedCents[output] : share;
                    outputs[output] = cents;
                    shared += cents;
                }
            }

            // The fallback: what the pool leaves after the fixed-value cycle outputs, with no other output and nothing left to make.
            var difference = 0m;
            if (fixedCents is not null && !order.HasOtherOutput && order.Denominator == order.Sharing.Aggregate(Rational.Zero, (a, o) => a + Rational.Of(o.Cost.Quantity * o.Weight)))
            {
                difference = pool - shared;
            }

            if (difference - order.Difference != 0m)
            {
                differences.Add(new Change(null, null, order, difference - order.Difference, false));
            }
        }

        foreach (var stream in system.Streams)
        {
            foreach (var line in stream.Lines.Where(l => l.Role == CycleSystem.Role.CycleOutput && l.Output is not null && outputs.ContainsKey(l.Output)))
            {
                targets[(stream.Index, line.Version, line.LineNo)] = outputs[line.Output!];
            }
        }

        // 3. Each stream closes at round(c × Q_close); its rest posts to its inventory adjustment account.
        var changes = new List<Change>();
        var rests = new List<Change>();
        var rows = new List<CostCycleStreamState>();
        foreach (var stream in system.Streams)
        {
            foreach (var line in stream.Lines.OrderBy(l => l.Date).ThenBy(l => l.Version).ThenBy(l => l.LineNo))
            {
                if (targets.TryGetValue((stream.Index, line.Version, line.LineNo), out var target) && target != line.Current)
                {
                    changes.Add(new Change(stream.Index, line, null, target - line.Current, false));
                }
            }

            if (stream.Dropped || c[stream.Index] is not { } unit)
            {
                continue;
            }

            var value = stream.StartValue + stream.Revaluations;
            foreach (var line in stream.Lines)
            {
                var v = Target(stream.Index, line);
                value += line.Line.Valuation switch
                {
                    StockValuation.Outbound or StockValuation.Fixed => -v,
                    StockValuation.None => 0m,
                    _ => v,
                };
            }

            var closing = floored[stream.Index] ? 0m : (unit * Rational.Of(stream.ClosingQuantity)).Round(decimals);
            var rest = value - closing;
            var stored = reads.Get<CostCycleStreamState>(InventoryM3bStreams.CostCycleStream(company, stream.ItemNo, stream.LocationCode, period));
            var restDelta = rest - (stored?.Rest ?? 0m);
            if (restDelta != 0m)
            {
                rests.Add(new Change(stream.Index, null, null, restDelta, true));
            }

            rows.Add(new CostCycleStreamState(stream.ItemNo, stream.LocationCode, period, system.Cycle.Key, unit.ToString(), unit.Round(6), stream.Quantity, stream.StartValue, stream.ClosingQuantity, closing, rest, floored[stream.Index]));
        }

        return new PlanResult([.. changes, .. differences, .. rests], rows, targets);
    }

    // --- posting --------------------------------------------------------------------------------------------------------------

    private static Decision Post(CompanyId company, CycleSystem system, List<Change> page, bool last, string? no, DateOnly end, Decision decision, IReadContext reads)
    {
        if (no is null)
        {
            return decision;
        }

        var currency = ManufacturingRules.AccountingCurrency(reads);
        var calendar = reads.Get<PeriodCalendar>(Periods.Calendar(company));
        var lines = new List<JournalLine>();
        var sales = new List<CogsAdjustmentState>();
        var pools = new Dictionary<int, decimal>();
        var notices = new SortedDictionary<string, List<CostNoticeLine>>(StringComparer.Ordinal);
        var source = InventoryM3bStreams.Source(system.Cycle.Key, system.Period);

        void Inventory(int stream, decimal amount)
        {
            var s = system.Streams[stream];
            pools[stream] = pools.GetValueOrDefault(stream) + amount;
            lines.Add(new JournalLine(s.Setup!.InventoryAccount, new Money(amount, currency), Dimensions.None, Description: $"{no} {s.ItemNo}", Stock: new StockRef(s.ItemNo, s.LocationCode)));
        }

        void Notice(string order, CostNoticeLine line)
        {
            if (!notices.TryGetValue(order, out var list))
            {
                list = [];
                notices[order] = list;
            }

            list.Add(line);
        }

        foreach (var change in page)
        {
            if (change.Order is { } order)
            {
                // The fallback's cost difference: WIP to the cost difference account.
                var setup = order.Setup!;
                var reference = new CostObjectRef(CostObjectKinds.ProductionOrder, order.OrderNo);
                lines.Add(new JournalLine(setup.WipAccount, new Money(-change.Delta, currency), Dimensions.None, Description: $"{no} {order.OrderNo}", CostObject: reference));
                lines.Add(new JournalLine(setup.CostDifferenceAccount, new Money(change.Delta, currency), Dimensions.None, Description: $"{no} {order.OrderNo}"));
                Notice(order.OrderNo, new CostNoticeLine(0, 0, new CostElements(Material: -change.Delta)) { Note = InventoryM3bStreams.Note(InventoryM3bStreams.DifferenceNote, order.OrderNo, "") });
                continue;
            }

            var stream = system.Streams[change.Stream!.Value];
            if (change.Rest)
            {
                Inventory(stream.Index, -change.Delta);
                lines.Add(new JournalLine(stream.Setup!.AdjustmentAccount, new Money(change.Delta, currency), Dimensions.None, Description: $"{no} {stream.ItemNo}"));
                continue;
            }

            var line = change.Line!;
            var outbound = line.Line.Valuation is StockValuation.Outbound or StockValuation.Fixed;
            var amount = outbound ? -change.Delta : change.Delta;
            var stored = reads.Get<CostCycleLineState>(CycleSettlementStreams.Line(company, stream.ItemNo, stream.LocationCode, line.Version, line.LineNo));
            decision = decision.AndSave(
                CycleSettlementStreams.Line(company, stream.ItemNo, stream.LocationCode, line.Version, line.LineNo),
                new CostCycleLineState(stream.ItemNo, stream.LocationCode, line.Version, line.LineNo, (stored?.Delta ?? 0m) + change.Delta));
            if (line.Role == CycleSystem.Role.Member && line.Row.Kind == StockMovementKind.TransferIn)
            {
                // A transfer between member streams posts once, from its transfer-out.
                continue;
            }

            Inventory(stream.Index, amount);
            if (outbound && line.Line.Paired is { } paired && system.Streams.FirstOrDefault(s => s.ItemNo == paired.ItemNo && s.LocationCode == paired.LocationCode) is { } to
                && to.Index != stream.Index && line.Row.Kind == StockMovementKind.TransferOut)
            {
                Inventory(to.Index, -amount);
                continue;
            }

            var account = line.Line.AdjustmentAccount ?? line.Line.OffsetAccount ?? stream.Setup!.AdjustmentAccount;
            lines.Add(Offset(account, -amount, line.Row, line.Line, stream.ItemNo));
            if (line.Line.CostObject is { Kind: CostObjectKinds.ProductionOrder } production)
            {
                var kind = line.Role == CycleSystem.Role.CycleOutput ? InventoryM3bStreams.OutputNote : InventoryM3bStreams.ConsumptionNote;
                var delta = line.Role == CycleSystem.Role.CycleOutput ? change.Delta : -amount;
                Notice(production.Id, new CostNoticeLine(line.Version, line.LineNo, new CostElements(Material: delta)) { Note = InventoryM3bStreams.Note(kind, stream.ItemNo, stream.LocationCode) });
            }
        }

        // Lines after the period that the costing worker took from the pool before this settlement: once, on the last page,
        // they are taken again as the worker would have taken them had the settled pool been there (MF226), so the order of
        // a settlement and a worker batch does not change the result.
        if (last)
        {
            foreach (var s in system.Streams.Where(s => s.Later.Count > 0))
            {
                var forwarded = Retake(company, s, pools.GetValueOrDefault(s.Index), (later, diff) =>
                {
                    var key = CycleSettlementStreams.Line(company, s.ItemNo, s.LocationCode, later.Version, later.LineNo);
                    decision = decision.AndSave(key, new CostCycleLineState(s.ItemNo, s.LocationCode, later.Version, later.LineNo, (reads.Get<CostCycleLineState>(key)?.Delta ?? 0m) + diff));
                    lines.Add(new JournalLine(s.Setup!.InventoryAccount, new Money(-diff, currency), Dimensions.None, Description: $"{no} {s.ItemNo}", Stock: new StockRef(s.ItemNo, s.LocationCode)));
                    var account = later.Line.AdjustmentAccount ?? later.Line.OffsetAccount ?? s.Setup.AdjustmentAccount;
                    lines.Add(Offset(account, diff, later.Row, later.Line, s.ItemNo));
                    if (later.Line.CostObject is { Kind: CostObjectKinds.ProductionOrder } production)
                    {
                        Notice(production.Id, new CostNoticeLine(later.Version, later.LineNo, new CostElements(Material: diff)) { Note = InventoryM3bStreams.Note(InventoryM3bStreams.ConsumptionNote, s.ItemNo, s.LocationCode) });
                    }
                }, currency.Decimals, reads);
                pools[s.Index] = pools.GetValueOrDefault(s.Index) - forwarded;
            }
        }

        var grouped = lines
            .GroupBy(l => (l.Account, l.Stock, l.CostObject, l.Party, l.Dimensions, l.EarlierSale))
            .Select(g => g.First() with { Amount = new Money(g.Sum(l => l.Amount.Amount), currency) })
            .Where(l => l.Amount.Amount != 0m)
            .ToArray();
        if (grouped.Length > 0)
        {
            decision = decision.AndPost(new JournalEntry(end, grouped, no));
        }

        foreach (var sale in sales)
        {
            decision = decision.AndSave(InventoryM2Streams.CogsAdjustment(company, no, sale.N), sale);
        }

        foreach (var (stream, delta) in pools.Where(p => p.Value != 0m).OrderBy(p => p.Key))
        {
            var s = system.Streams[stream];
            var state = reads.Get<CostState>(InventoryStreams.Cost(company, s.ItemNo, s.LocationCode));
            decision = decision.AndEmit(InventoryStreams.Cost(company, s.ItemNo, s.LocationCode), CycleCostEvents.PoolRevaluation(s.ItemNo, s.LocationCode, state, end, no, delta));
        }

        foreach (var (order, list) in notices)
        {
            decision = CostNotices.Send(company, InventoryM2Streams.ProductionTarget(order), source, end, list, decision, reads);
        }

        return decision;

        // The offset of a line's change; a sale's (an outbound line with a party) also gets its cogs-adjustment record, as the
        // costing worker's forwarded shares do (MF185).
        JournalLine Offset(string account, decimal amount, StockMovementRow row, StockMovementLine line, string itemNo)
        {
            var sale = line.Valuation == StockValuation.Outbound && line.Party is not null;
            var earlierSale = sale && (calendar?.Find(end) is { } open ? row.PostingDate < open.Start : CycleMembers.MonthStart(row.PostingDate) < CycleMembers.MonthStart(end));
            if (sale && amount != 0m)
            {
                sales.Add(new CogsAdjustmentState(
                    end, no!, sales.Count + 1, account, amount, itemNo, row.DocumentNo, row.PostingDate,
                    Guid.TryParse(line.Party!.Id, out var customer) ? customer : null, earlierSale));
            }

            return new JournalLine(account, new Money(amount, currency), line.OffsetDimensions ?? Dimensions.None, Description: $"{no} {itemNo}",
                Party: line.Party, CostObject: line.CostObject, EarlierSale: earlierSale);
        }
    }

    /// <summary>True when a stream's later lines would change on a re-take with no pool change of this run (a revaluation since).</summary>
    private static bool NeedsRetake(CompanyId company, CycleSystem system, IReadContext reads)
    {
        var currency = ManufacturingRules.AccountingCurrency(reads);
        return system.Streams.Any(s => s.Later.Count > 0 && Retake(company, s, 0m, (_, _) => { }, currency.Decimals, reads) != 0m);
    }

    /// <summary>
    /// Takes a stream's lines after the period again from its pool at the period's end plus <paramref name="delta"/>, in
    /// the worker's order (by date; on a date the movements before the notices), as the worker does: an outbound line
    /// the average rule, a fixed line of its own stream its own value capped at the pool, a revaluation notice into the
    /// pool; a transfer-out keeps its value (its destination is not re-costed here). Reports each change and returns
    /// their sum (what the pool forwarded).
    /// </summary>
    private static decimal Retake(CompanyId company, CycleSystem.StreamInput s, decimal delta, Action<CycleSystem.LineInput, decimal> changed, int decimals, IReadContext reads)
    {
        if (reads.Get<CostState>(InventoryStreams.Cost(company, s.ItemNo, s.LocationCode)) is not { } state)
        {
            return 0m;
        }

        // The pool at the period's end: the current pool less what came after it.
        decimal value = state.PoolValue, quantity = state.PoolQuantity;
        foreach (var later in s.Later)
        {
            var (q, v) = CycleSystem.Signed(later.Line, later.Current);
            value -= v;
            quantity -= q;
        }

        value -= s.LaterRevaluations.Sum(r => r.Delta);
        value += delta;
        var forwarded = 0m;
        var events = s.Later.Select(l => (l.Date, Kind: 0, Line: (CycleSystem.LineInput?)l, Delta: 0m))
            .Concat(s.LaterRevaluations.Select(r => (r.Date, Kind: 1, Line: (CycleSystem.LineInput?)null, r.Delta)))
            .OrderBy(e => e.Date).ThenBy(e => e.Kind).ThenBy(e => e.Line?.Version ?? 0).ThenBy(e => e.Line?.LineNo ?? 0);
        foreach (var e in events)
        {
            if (e.Line is not { } later)
            {
                value += e.Delta;
                continue;
            }

            var own = later.Line.Valuation == StockValuation.Fixed && later.Line.Paired is { } p && p.ItemNo == s.ItemNo && p.LocationCode == s.LocationCode;
            if (!(later.Line.Valuation == StockValuation.Outbound || own) || later.Row.Kind == StockMovementKind.TransferOut || quantity <= 0m)
            {
                var (q, v) = CycleSystem.Signed(later.Line, later.Current);
                value += v;
                quantity += q;
                continue;
            }

            var take = later.Quantity == quantity ? value
                : own ? Math.Min(Math.Abs(later.Line.Value), value)
                : ManufacturingRules.Round(value * later.Quantity / quantity, decimals);
            var diff = take - later.Current;
            value -= take;
            quantity -= later.Quantity;
            if (diff != 0m)
            {
                forwarded += diff;
                changed(later, diff);
            }
        }

        return forwarded;
    }
}
