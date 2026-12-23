using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>A linear form const + Σ coeff_t × c_t over the member streams' unit costs (exact).</summary>
internal sealed class Lin
{
    public Rational Const { get; private set; } = Rational.Zero;

    public SortedDictionary<int, Rational> Coeff { get; } = [];

    public static Lin Of(decimal value) => new Lin().Add(Rational.Of(value));

    public static Lin Term(int stream, Rational coefficient) => new Lin().Add(stream, coefficient);

    public Lin Add(Rational value)
    {
        Const += value;
        return this;
    }

    public Lin Add(int stream, Rational coefficient)
    {
        var next = Coeff.GetValueOrDefault(stream, Rational.Zero) + coefficient;
        if (next.IsZero)
        {
            Coeff.Remove(stream);
        }
        else
        {
            Coeff[stream] = next;
        }

        return this;
    }

    public Lin Add(Lin other, Rational? factor = null)
    {
        var f = factor ?? new Rational(1, 1);
        Add(other.Const * f);
        foreach (var (stream, c) in other.Coeff)
        {
            Add(stream, c * f);
        }

        return this;
    }

    public Lin Copy() => new Lin().Add(this);

    public Rational Evaluate(IReadOnlyList<Rational?> c)
    {
        var total = Const;
        foreach (var (stream, coefficient) in Coeff)
        {
            total += coefficient * (c[stream] ?? Rational.Zero);
        }

        return total;
    }

    public string Text(IReadOnlyList<CycleSystem.StreamInput> streams, int decimals)
    {
        var parts = new List<string>();
        foreach (var (stream, coefficient) in Coeff)
        {
            parts.Add(Number(coefficient) + " c(" + streams[stream].ItemNo + "/" + streams[stream].LocationCode + ")");
        }

        if (!Const.IsZero || parts.Count == 0)
        {
            parts.Add(Const.Round(decimals).ToString("0.00", CultureInfo.InvariantCulture));
        }

        return string.Join(" + ", parts);
    }

    private static string Number(Rational r) =>
        r.Denominator.IsOne ? r.Numerator.ToString(CultureInfo.InvariantCulture) : r.Round(6).ToString("0.######", CultureInfo.InvariantCulture);
}

/// <summary>
/// The system of a production cycle in one period (docs/specs/manufacturing.md, "Cyclic production (M3b)"): the member
/// streams with their quantity Q_s, known value K_s and linear terms, and the cycle orders with their period pools. Read
/// from committed rows only (movement rows, cost rows, production cost states; never a stock or order stream), so the
/// handler, the reads, the close blocker and the worker build the same system. Pure.
/// </summary>
internal sealed class CycleSystem
{
    private CycleSystem(ProductionCycle cycle, DateOnly start, DateOnly end)
    {
        Cycle = cycle;
        Start = start;
        End = end;
    }

    public ProductionCycle Cycle { get; }

    public DateOnly Start { get; }

    public DateOnly End { get; }

    public string Period => CycleMembers.Period(Start);

    public List<StreamInput> Streams { get; } = [];

    public List<OrderInput> Orders { get; } = [];

    /// <summary>The first stream or order with unprocessed rows or notices dated on or before the period's end.</summary>
    public (string Stream, string Command)? Pending { get; private set; }

    /// <summary>True when a member stream moved, or a cycle order changed, in the period (cycle activity).</summary>
    public bool Activity { get; private set; }

    public int Decimals { get; private set; } = 2;

    private Func<StockMovementRow, int, decimal?>? _actual;

    private string? _previous;

    /// <summary>The kind of a period line of a member stream.</summary>
    internal enum Role
    {
        External,
        Outbound,
        CycleOutput,
        Member,
        FixedExternal,
        Cancelled,
        Charge,

        /// <summary>Goods moved to another member location and sent back in the period: the two lines at the location they came from (#923).</summary>
        SentBack,
    }

    internal sealed class StreamInput(string itemNo, string locationCode, int index)
    {
        public string ItemNo { get; } = itemNo;

        public string LocationCode { get; } = locationCode;

        public int Index { get; } = index;

        public decimal StartQuantity { get; set; }

        public decimal StartValue { get; set; }

        public decimal Quantity { get; set; }

        public decimal ClosingQuantity { get; set; }

        public Rational Known { get; set; } = Rational.Zero;

        public Lin Terms { get; } = new();

        public List<string> TermTexts { get; } = [];

        public List<LineInput> Lines { get; } = [];

        /// <summary>The stream's lines dated after the period that are costed already (their values follow the settled pool).</summary>
        public List<LineInput> Later { get; } = [];

        /// <summary>The applied revaluation notices to the stream (an average pool's revaluations) dated inside the period: known values.</summary>
        public decimal Revaluations { get; set; }

        /// <summary>Of <see cref="Revaluations"/>, what names an arrival of the period.</summary>
        public List<(LineInput Line, decimal Delta)> Arrivals { get; } = [];

        /// <summary>The applied revaluation notices dated after the period, with their dates (the later re-take replays them).</summary>
        public List<(DateOnly Date, decimal Delta)> LaterRevaluations { get; } = [];

        public InventoryPostingSetupState? Setup { get; set; }

        /// <summary>The stream's cost position (in the base): a line after the period at or below it is costed, so the final block re-takes it.</summary>
        public long Position { get; set; }

        /// <summary>C3's mark (decision 100): the highest movement version this build read, the last one existing.</summary>
        public long ScanVersion { get; set; }

        /// <summary>C3: the versions up to <see cref="ScanVersion"/> of the movement rows with a line dated after the period, ascending.</summary>
        public List<long> LaterVersions { get; } = [];

        /// <summary>C3: the highest applied notice number this build read.</summary>
        public long ScanNotice { get; set; }

        /// <summary>C3: the numbers up to <see cref="ScanNotice"/> of the applied notices dated after the period, ascending.</summary>
        public List<long> LaterNotices { get; } = [];

        public bool Dropped => Quantity == 0m;

        public string Key => ItemNo + ":" + LocationCode;
    }

    /// <summary>
    /// A line of a member stream. Its current value (its <c>cost-movement</c> row plus its <c>cost-cycle-line</c> row) is
    /// read only when something asks for it (decision 98, C1): the build reads it for the lines whose value is an input of
    /// the equations, a settlement page for its own lines and the final block for the lines it re-takes.
    /// </summary>
    internal sealed class LineInput(StockMovementRow row, StockMovementLine line, int lineNo, DateOnly date, Func<LineValue> current)
    {
        private LineValue? _current;

        public StockMovementRow Row { get; } = row;

        public StockMovementLine Line { get; } = line;

        public int LineNo { get; } = lineNo;

        public DateOnly Date { get; } = date;

        public decimal Quantity => Math.Abs(Line.Quantity);

        /// <summary>The line's current value, read on first use.</summary>
        public decimal Current => Value.Current + Noticed;

        /// <summary>The part of <see cref="Current"/> that late costs gave the goods the line took (#923).</summary>
        public decimal Late => Value.Late;

        /// <summary>What notices gave an arrival whose value is no input: from another member, or cancelled (#923).</summary>
        public decimal Noticed { get; set; }

        /// <summary>True when the line's cost may have changed since it was costed: its <c>cost-line</c> row is one more name.</summary>
        public bool Changed { get; init; }

        private LineValue Value => _current ??= current();

        public Role Role { get; set; }

        /// <summary>The member stream a transfer-in or follows line takes its unit cost from.</summary>
        public int? Source { get; set; }

        /// <summary>The source line a member, follows or cancelled line takes its cents from.</summary>
        public StockLineRef? SourceLine { get; set; }

        /// <summary>The cycle output a cycle-output line is.</summary>
        public OutputInput? Output { get; set; }

        public long Version => Row.Version;

        public StockLineRef Ref(StreamInput stream) => new(stream.ItemNo, stream.LocationCode, Row.Version, LineNo);
    }

    /// <param name="Current">What the line changed the pool by, as costed, as late costs changed it, and as cycle settlements changed it.</param>
    /// <param name="Late">Of an outgoing line: what late costs gave its goods.</param>
    internal readonly record struct LineValue(decimal Current, decimal Late);

    internal sealed class OrderInput(string orderNo, ProductionCostState state)
    {
        public string OrderNo { get; } = orderNo;

        public ProductionCostState State { get; } = state;

        /// <summary>P_o,p: the order's period pool.</summary>
        public Lin Pool { get; } = new();

        /// <summary>The order's cost lines in the pool (value at the period's end, or a member consumption of the period).</summary>
        public List<(ProductionCostLine Line, decimal Value, int? Stream)> Lines { get; } = [];

        /// <summary>The outputs of the period that share the pool (co-products and cycle outputs), output order.</summary>
        public List<OutputInput> Sharing { get; } = [];

        /// <summary>The returned outputs of the period.</summary>
        public List<OutputInput> Returned { get; } = [];

        /// <summary>The fixed values to subtract from the pool (by-products, earlier outputs, returned of earlier periods).</summary>
        public decimal Subtracted { get; set; }

        /// <summary>D: Σ S of the period's sharing outputs + p × W_rem.</summary>
        public Rational Denominator { get; set; } = Rational.Zero;

        /// <summary>True when the order has a co-product output in the period that is not a cycle output.</summary>
        public bool HasOtherOutput { get; set; }

        /// <summary>What the order already sent to the cost difference account for the period (the fallback).</summary>
        public decimal Difference { get; set; }

        public ManufacturingPostingSetupState? Setup => State.Detail?.Setup;
    }

    internal sealed class OutputInput(ProductionOutputCost cost, BomOutputRole role, decimal weight)
    {
        public ProductionOutputCost Cost { get; } = cost;

        public BomOutputRole Role { get; } = role;

        public decimal Weight { get; } = weight;

        public int? Stream { get; set; }

        public bool IsCycle { get; set; }

        /// <summary>A returned output's component, consumed quantity q_oj and value V_oj.</summary>
        public string? Component { get; set; }

        public decimal ComponentQuantity { get; set; }

        public Lin ComponentValue { get; set; } = new();

        /// <summary>The returned quantity of the component before this output (earlier periods included).</summary>
        public decimal ReturnedBefore { get; set; }

        public decimal ReturnedValueBefore { get; set; }

        /// <summary>The output's value in the system (a term).</summary>
        public Lin Value { get; set; } = new();

        public decimal Current => Cost.Posted;

        public string OrderNo { get; set; } = "";
    }

    /// <summary>Builds the system of <paramref name="cycle"/> for the month starting <paramref name="start"/>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="cycle">The cycle, or for <paramref name="actual"/> a loop cut by standard items.</param>
    /// <param name="start">The month's first day.</param>
    /// <param name="reads">The reads.</param>
    /// <param name="actual">
    /// For a loop cut by standard items (decision 40, information only): an inbound line's actual value instead of its
    /// costed value (a standard receipt at its stated value), or null to keep it; the orders are those the members' lines
    /// name, and every member output of them is a term.
    /// </param>
    /// <param name="readAll">
    /// Read every line's current value, as the build before #788 did (the test option
    /// <see cref="CycleSettlementOptions.ReadAllLineValues"/>, MF339); otherwise only the values that are inputs (decision 98).
    /// </param>
    public static CycleSystem Build(CompanyId company, ProductionCycle cycle, DateOnly start, IReadContext reads, Func<StockMovementRow, int, decimal?>? actual = null, bool readAll = false)
    {
        var end = start.AddMonths(1).AddDays(-1);
        var system = new CycleSystem(cycle, start, end) { Decimals = ManufacturingRules.AccountingCurrency(reads).Decimals, _actual = actual };
        var members = new HashSet<string>(cycle.Members, StringComparer.Ordinal);
        var entries = reads.Get<StockDirectoryRow>(InventoryStreams.Directory(company))?.Entries ?? [];
        foreach (var entry in entries.Where(e => members.Contains(e.ItemNo)).OrderBy(e => e.ItemNo, StringComparer.Ordinal).ThenBy(e => e.LocationCode, StringComparer.Ordinal))
        {
            system.Streams.Add(new StreamInput(entry.ItemNo, entry.LocationCode, system.Streams.Count));
        }

        // The cycle orders: the period's cost-cycle-order rows of every member.
        var orders = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var member in cycle.Members)
        {
            var keys = reads.Get<RecordKeys>(CycleSettlementStreams.OrderDirectory(company, member, system.Period))?.Keys ?? [];
            foreach (var key in keys)
            {
                orders.Add(key[(key.LastIndexOf(':') + 1)..]);
            }
        }

        var previous = CycleMembers.Period(start.AddMonths(-1));
        foreach (var stream in system.Streams)
        {
            system.ReadStream(company, stream, previous, reads);
            if (actual is not null)
            {
                foreach (var line in stream.Lines.Where(l => l.Line.CostObject is { Kind: CostObjectKinds.ProductionOrder }))
                {
                    orders.Add(line.Line.CostObject!.Id);
                }
            }
        }

        foreach (var no in orders)
        {
            if (ProductionCostRows.Get(reads, company, no) is { } state)
            {
                system.Orders.Add(new OrderInput(no, state));
                system.Activity = true;
            }
        }

        foreach (var order in system.Orders)
        {
            system.ReadOrder(company, order, reads);
        }

        // A resettled earlier period makes this one stale (decision 57), even when its start values come out the same.
        system._previous = reads.Get<CostCycleState>(InventoryM3bStreams.CostCycle(company, cycle.Key, previous))?.Fingerprint;

        // Pass 1 classified the lines without their values; pass 2 reads the values that are inputs (decision 98).
        system.Link();
        system.ReadInputs(readAll);
        return system;
    }

    /// <summary>
    /// C1's second pass: the current value of every external and <c>fixed</c> external line (a line valued <c>none</c> has
    /// none), of both lines of a cancelled pair, and of a dropped stream's outbound lines (their targets fall back to it);
    /// with <paramref name="readAll"/>, of every line, after the period included. The lines before the period were read
    /// in the scan when the stream has no previous row.
    /// </summary>
    private void ReadInputs(bool readAll)
    {
        foreach (var stream in Streams)
        {
            foreach (var line in stream.Lines)
            {
                if (readAll || IsInput(stream, line))
                {
                    _ = line.Current;
                }
            }

            foreach (var line in stream.Later.Where(_ => readAll))
            {
                _ = line.Current;
            }
        }
    }

    /// <summary>True when a line's current value is an input of the system (decision 98).</summary>
    internal static bool IsInput(StreamInput stream, LineInput line) => line.Role switch
    {
        Role.External => line.Line.Valuation != StockValuation.None,
        Role.FixedExternal => true,
        // The reversal of a transfer from another member takes its value from the arrival.
        Role.Cancelled => line.Source is null,
        Role.Outbound => stream.Dropped,
        _ => false,
    };

    /// <summary>A line's value as an input of the fingerprint and K: 0 for a line valued <c>none</c>, which has no value.</summary>
    internal static decimal InputValue(LineInput line) => line.Line.Valuation == StockValuation.None ? 0m : line.Current;

    private int? StreamOf(string item, string location) => Streams.FirstOrDefault(s => s.ItemNo == item && s.LocationCode == location)?.Index;

    private void ReadStream(CompanyId company, StreamInput stream, string previous, IReadContext reads)
    {
        var item = ManufacturingRules.Item(company, stream.ItemNo, reads);
        stream.Setup = item is null ? null : reads.Get<InventoryPostingSetupState>(InventoryStreams.PostingSetup(company, item.ProductGroup));
        var cost = reads.Get<CostState>(InventoryStreams.Cost(company, stream.ItemNo, stream.LocationCode));
        stream.Position = cost?.Position ?? 0;
        var changedTo = cost?.ChangedTo ?? 0;
        var settled = reads.Get<CostCycleStreamState>(InventoryM3bStreams.CostCycleStream(company, stream.ItemNo, stream.LocationCode, previous));
        decimal startQuantity = 0m, startValue = 0m;
        long lastDue = 0;

        // C3 (decision 100): with the previous period's marks, only the rows it listed (dated after its end) and those above
        // its mark; every other row is dated on or before its end, so it is due and its value is in the row's closing.
        var marked = settled is { ScanVersion: { } scan, LaterVersions: { } listed } ? (Scan: scan, Listed: listed) : ((long Scan, IReadOnlyList<long> Listed)?)null;
        if (marked is { } m)
        {
            var listedSet = m.Listed.ToHashSet();
            var skipped = m.Scan;
            while (skipped > 0 && listedSet.Contains(skipped))
            {
                skipped--;
            }

            lastDue = skipped;
            stream.ScanVersion = m.Scan;
        }

        foreach (var version in Versions(marked))
        {
            var row = reads.Get<StockMovementRow>(InventoryStreams.Movement(company, stream.ItemNo, stream.LocationCode, version));
            if (row is null)
            {
                if (marked is { } mk && version <= mk.Scan)
                {
                    continue;
                }

                break;
            }

            stream.ScanVersion = Math.Max(stream.ScanVersion, version);
            var after = false;
            for (var i = 0; i < row.Lines.Count; i++)
            {
                var line = row.Lines[i];
                var date = line.ChargeDate ?? row.PostingDate;
                var lineNo = i + 1;
                var at = version;
                if (date > End)
                {
                    after = true;

                    // A line after the period is costed when its version is at or below the cost position (C2): the final
                    // block re-takes it, and reads its value only then.
                    if (_actual is null && version <= stream.Position)
                    {
                        stream.Later.Add(new LineInput(row, line, lineNo, date, () => ValueOf(company, row, lineNo, at <= changedTo, reads)) { Changed = at <= changedTo && MayChange(row, line) });
                    }

                    continue;
                }

                lastDue = Math.Max(lastDue, version);
                if (date < Start)
                {
                    // Its value counts in the start only without a previous row (decision 98); with one, the start is its closing.
                    if (settled is null)
                    {
                        // Books of before #923 do not say which lines a late cost changed, so each is looked at.
                        var (q, v) = Signed(line, ValueOf(company, row, lineNo, changed: true, reads).Current);
                        startQuantity += q;
                        startValue += v;
                    }

                    continue;
                }

                Activity = true;
                var actual = _actual;
                var stockRow = row;
                stream.Lines.Add(new LineInput(row, line, lineNo, date, () => actual?.Invoke(stockRow, lineNo) is { } value ? new LineValue(value, 0m) : ValueOf(company, stockRow, lineNo, at <= changedTo, reads)) { Changed = at <= changedTo && MayChange(row, line) });
            }

            if (after)
            {
                stream.LaterVersions.Add(version);
            }
        }

        stream.LaterVersions.Sort();

        // A late cost that is passed on in part (it came before the item was a member) is due whatever its date: the lines have only some of it.
        if (cost is null || cost.Position < lastDue || cost.Forwarding.Count > 0)
        {
            Pending ??= (InventoryM2Streams.StockTarget(stream.ItemNo, stream.LocationCode), ContractNameAttribute.Of(typeof(AdjustCost))!);
        }

        var target = InventoryM2Streams.StockTarget(stream.ItemNo, stream.LocationCode);
        var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, target));
        // One that is applied in part (#1005) is due whatever its date: some of it is in the stream's pool, and below only whole ones count.
        if (inbox is not null && inbox.Applied < inbox.Counter && (inbox.AppliedLines is not null || (inbox.PendingMinDate is { } due && due <= End)))
        {
            Pending ??= (target, ContractNameAttribute.Of(typeof(AdjustCost))!);
        }

        // Notices to the stream (revaluations from other costings): dated before the period they count in its start value,
        // inside it in its known value K, after it they are replayed by the later re-take. With the previous period's marks,
        // only the notices it listed and those above its mark (C3).
        var applied = inbox?.Applied ?? 0;
        stream.ScanNotice = Math.Max(applied, settled?.ScanNotice ?? 0);
        IEnumerable<long> numbers = settled is { ScanNotice: { } noticeMark, LaterNotices: { } laterNotices }
            ? laterNotices.Concat(Range(noticeMark + 1, applied))
            : Range(1, applied);
        Dictionary<(long, int), LineInput>? lines = null;
        foreach (var n in numbers)
        {
            if (reads.Get<CostNoticeState>(InventoryM2Streams.CostNotice(company, target, n)) is not { } notice)
            {
                continue;
            }

            var delta = notice.Lines.Sum(l => l.Delta.Total);
            if (notice.Date < Start)
            {
                startValue += delta;
            }
            else if (notice.Date <= End)
            {
                stream.Revaluations += delta;
                Activity |= delta != 0m;
                lines ??= stream.Lines.ToDictionary(l => (l.Version, l.LineNo));
                foreach (var named in notice.Lines)
                {
                    if (lines.TryGetValue((named.Version, named.Line), out var arrival))
                    {
                        stream.Arrivals.Add((arrival, named.Delta.Total));
                    }
                }
            }
            else
            {
                stream.LaterNotices.Add(n);
                if (_actual is null)
                {
                    stream.LaterRevaluations.Add((notice.Date, delta));
                }
            }
        }

        stream.LaterNotices.Sort();
        if (settled is not null)
        {
            stream.StartQuantity = settled.ClosingQuantity;
            stream.StartValue = settled.ClosingValue;
        }
        else
        {
            stream.StartQuantity = startQuantity;
            stream.StartValue = startValue;
        }

        static IEnumerable<long> Versions((long Scan, IReadOnlyList<long> Listed)? marks)
        {
            if (marks is { } m)
            {
                foreach (var version in m.Listed)
                {
                    yield return version;
                }
            }

            for (var version = (marks?.Scan ?? 0) + 1; ; version++)
            {
                yield return version;
            }
        }

        static IEnumerable<long> Range(long from, long to)
        {
            for (var n = from; n <= to; n++)
            {
                yield return n;
            }
        }
    }

    /// <summary>A line's quantity and value as they change the stream's pool.</summary>
    internal static (decimal Quantity, decimal Value) Signed(StockMovementLine line, decimal value) => line.Valuation switch
    {
        StockValuation.Outbound or StockValuation.Fixed => (-Math.Abs(line.Quantity), -value),
        StockValuation.Revalue => (0m, value),
        StockValuation.None => (0m, 0m),
        _ => (Math.Abs(line.Quantity), value),
    };

    /// <summary>
    /// What a line changed the pool by: as costed, plus what late costs changed since (#923) and what cycle settlements changed. Goods that
    /// left take their late part along, also those of a transfer, which passes it on in a notice and does not have it in its actual
    /// cost. What a notice brought an arrival is not here: the stream counts its notices itself. When no late cost
    /// <paramref name="changed"/> the line since it was costed, its <c>cost-line</c> row is not read.
    /// </summary>
    internal static LineValue ValueOf(CompanyId company, StockMovementRow row, int lineNo, bool changed, IReadContext reads)
    {
        var line = row.Lines[lineNo - 1];
        var settled = reads.Get<CostCycleLineState>(CycleSettlementStreams.Line(company, row.ItemNo, row.LocationCode, row.Version, lineNo))?.Delta ?? 0m;
        if (reads.Get<CostMovementRow>(InventoryStreams.CostMovement(company, row.ItemNo, row.LocationCode, row.Version, lineNo)) is not { } costed)
        {
            return new LineValue(settled, 0m);
        }

        if (!MayChange(row, line))
        {
            return new LineValue(costed.Actual + settled, 0m);
        }

        var now = costed.Actual;
        var held = false;
        if (changed && reads.Get<CostLineState>(InventoryM2Streams.CostLine(company, row.ItemNo, row.LocationCode, row.Version, lineNo)) is { } cost)
        {
            held = true;

            // A row of before #911 has only what came later of an average item's outgoing line.
            now = cost.Later is null && costed.Takes.Count == 0 && line.Valuation != StockValuation.Follows ? costed.Actual + cost.Actual.Total : cost.Actual.Total;
        }

        if (line.Valuation == StockValuation.Follows)
        {
            return new LineValue(now + settled, 0m);
        }

        // A transfer's costed actual leaves its late part out; its cost-line row, which costing writes with it, has it.
        var late = costed.Late ?? 0m;
        var passes = late != 0m && LeavesByTransfer(company, row, line, reads);
        var value = passes && !held ? now + late : now;
        return new LineValue(value + settled, value - (passes ? costed.Actual : costed.Actual - late));
    }

    /// <summary>True for a line whose cost a late cost can change after it was costed: goods that left, and goods of the same stream brought back.</summary>
    private static bool MayChange(StockMovementRow row, StockMovementLine line) =>
        line.Valuation is StockValuation.Outbound or StockValuation.Fixed || (line.Valuation == StockValuation.Follows && line.Paired is { } source && IsOf(row, source));

    private static bool IsOf(StockMovementRow row, StockLineRef line) => line.ItemNo == row.ItemNo && line.LocationCode == row.LocationCode;

    /// <summary>True for a transfer-out and for a transfer sent back: the other location gets the late part in a notice.</summary>
    private static bool LeavesByTransfer(CompanyId company, StockMovementRow row, StockMovementLine line, IReadContext reads)
    {
        if (line.Paired is not { } paired)
        {
            return false;
        }

        if (line.Valuation == StockValuation.Outbound || !IsOf(row, paired))
        {
            return line.Valuation == StockValuation.Outbound && !IsOf(row, paired);
        }

        return reads.Get<StockMovementRow>(InventoryStreams.Movement(company, row.ItemNo, row.LocationCode, paired.Version))?.Lines.ElementAtOrDefault(paired.Line - 1)
            is { Valuation: StockValuation.Follows, Paired: { } source } && !IsOf(row, source);
    }

    private void ReadOrder(CompanyId company, OrderInput order, IReadContext reads)
    {
        var state = order.State;
        var last = 0L;
        for (var version = state.Position + 1; ; version++)
        {
            var row = reads.Get<ProductionMovementRow>(ProductionStreams.Movement(company, order.OrderNo, version));
            if (row is null)
            {
                break;
            }

            if (row.PostingDate <= End)
            {
                last = version;
            }
        }

        var target = InventoryM2Streams.ProductionTarget(order.OrderNo);
        var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, target));
        if (last > 0 || (inbox is not null && inbox.Applied < inbox.Counter && inbox.PendingMinDate is { } due && due <= End))
        {
            Pending ??= (target, ContractNameAttribute.Of(typeof(AdjustProductionCost))!);
        }
    }

    /// <summary>Classifies the period lines and builds every order's pool and the streams' equations.</summary>
    private void Link()
    {
        // The orders' cost lines and outputs.
        foreach (var order in Orders)
        {
            BuildOrder(order);
        }

        SendBack();
        foreach (var stream in Streams)
        {
            var quantity = stream.StartQuantity;
            var closing = stream.StartQuantity;
            var known = Rational.Of(stream.StartValue + stream.Revaluations);
            foreach (var line in stream.Lines)
            {
                var (q, _) = Signed(line.Line, 0m);
                closing += q;
                if (line.Role is Role.SentBack or Role.Cancelled)
                {
                    continue;
                }

                switch (line.Line.Valuation)
                {
                    case StockValuation.Revalue:
                        line.Role = line.Line.Difference is null ? Role.External : Role.Charge;
                        known += Rational.Of(line.Line.Difference ?? line.Current);
                        continue;
                    case StockValuation.None:
                        line.Role = Role.External;
                        continue;
                    case StockValuation.Outbound:
                        line.Role = Role.Outbound;
                        continue;
                    case StockValuation.Fixed:
                        if (line.Line.Paired is { } back && Find(back) is { } source && source.Line.Date >= Start)
                        {
                            // An output reversal of an inbound line of this period: the two cancel.
                            line.Role = Role.Cancelled;
                            line.SourceLine = back;
                            if (source.Line.Role == Role.External)
                            {
                                known -= Rational.Of(source.Line.Current);
                            }

                            source.Line.Role = Role.Cancelled;
                            if (source.Line.Output is { } output)
                            {
                                output.IsCycle = false;
                            }

                            quantity -= source.Line.Quantity;
                            continue;
                        }

                        line.Role = Role.FixedExternal;
                        quantity -= line.Quantity;
                        known -= Rational.Of(line.Current);
                        continue;
                }

                quantity += line.Quantity;
                if (line.Row.Kind == StockMovementKind.Output && line.Line.CostObject is { Kind: CostObjectKinds.ProductionOrder } reference
                    && Orders.FirstOrDefault(o => o.OrderNo == reference.Id) is { } order
                    && order.Sharing.Concat(order.Returned).FirstOrDefault(o => o.Cost.Stock is { } st && st.ItemNo == stream.ItemNo && st.LocationCode == stream.LocationCode && st.Version == line.Version && st.Line == line.LineNo) is { IsCycle: true } cycleOutput)
                {
                    line.Role = Role.CycleOutput;
                    line.Output = cycleOutput;
                    cycleOutput.Stream = stream.Index;
                    continue;
                }

                if (line.Line.Paired is { } paired && StreamOf(paired.ItemNo, paired.LocationCode) is { } from && from != stream.Index
                    && Find(paired) is { } pairedLine && pairedLine.Line.Date >= Start && pairedLine.Line.Line.Valuation != StockValuation.Fixed
                    && line.Line.Valuation is StockValuation.Follows or StockValuation.Stated)
                {
                    // A transfer-in from, or a follows line of an outbound of, another member stream in the period. Goods of an earlier
                    // month sent back leave the other location at their own value, not at its unit cost, so they are external here (#923).
                    line.Role = Role.Member;
                    line.Source = from;
                    line.SourceLine = paired;
                    stream.Terms.Add(from, Rational.Of(line.Quantity));
                    stream.TermTexts.Add(line.Quantity.ToString("0.######", CultureInfo.InvariantCulture) + " × c(" + paired.ItemNo + "/" + paired.LocationCode + ")");
                    continue;
                }

                if (line.Line.Valuation == StockValuation.Follows && line.Line.Paired is { } own && own.ItemNo == stream.ItemNo && own.LocationCode == stream.LocationCode
                    && Find(own) is { } ownLine && ownLine.Line.Date >= Start && ownLine.Line.Role == Role.Outbound)
                {
                    line.Role = Role.Member;
                    line.Source = stream.Index;
                    line.SourceLine = own;
                    stream.Terms.Add(stream.Index, Rational.Of(line.Quantity));
                    stream.TermTexts.Add(line.Quantity.ToString("0.######", CultureInfo.InvariantCulture) + " × c(" + own.ItemNo + "/" + own.LocationCode + ")");
                    continue;
                }

                line.Role = Role.External;
                known += Rational.Of(line.Current);
            }

            stream.Quantity = quantity;
            stream.ClosingQuantity = closing;
            stream.Known = known;
        }

        // An arrival from another member takes its value from there, late part included, and a cancelled one goes with its reversal: what a
        // notice brought it is a part of its own value, not one more known value (#923).
        foreach (var stream in Streams)
        {
            foreach (var (line, delta) in stream.Arrivals.Where(a => a.Line.Role is Role.Member or Role.Cancelled or Role.SentBack))
            {
                line.Noticed += delta;
                stream.Revaluations -= delta;
                stream.Known -= Rational.Of(delta);
            }
        }

        // The cycle outputs' terms, now that their streams are known.
        foreach (var order in Orders)
        {
            foreach (var output in order.Sharing.Concat(order.Returned).Where(o => o.IsCycle && o.Stream is not null))
            {
                Streams[output.Stream!.Value].Terms.Add(output.Value);
                Streams[output.Stream.Value].TermTexts.Add(output.Cost.Quantity.ToString("0.######", CultureInfo.InvariantCulture) + " from " + order.OrderNo + ": " + output.Value.Text(Streams, Decimals));
            }
        }
    }

    /// <summary>
    /// A transfer between member streams reversed in the same period leaves nothing behind: its four lines enter no equation, and all
    /// have the value the goods arrived with. What a late cost of theirs left on goods that went out in between so comes back too (#923).
    /// </summary>
    private void SendBack()
    {
        foreach (var stream in Streams)
        {
            foreach (var back in stream.Lines)
            {
                if (back.Line is { Valuation: StockValuation.Follows, Paired: { } left } && Find(left) is { } leaving && leaving.Stream != stream
                    && leaving.Line.Date >= Start && leaving.Line.Line is { Valuation: StockValuation.Fixed, Paired: { } arrived }
                    && Find(arrived) is { } arrival && arrival.Line.Date >= Start && arrival.Line.Line is { Valuation: StockValuation.Follows, Paired: { } sent }
                    && Find(sent) is { } first && first.Stream == stream && first.Line.Date >= Start && first.Line.Line.Valuation == StockValuation.Outbound)
                {
                    arrival.Line.Role = Role.Cancelled;
                    (leaving.Line.Role, leaving.Line.Source, leaving.Line.SourceLine) = (Role.Cancelled, leaving.Stream.Index, arrived);
                    (back.Role, back.Source, back.SourceLine) = (Role.SentBack, leaving.Stream.Index, arrived);
                    (first.Line.Role, first.Line.Source, first.Line.SourceLine) = (Role.SentBack, leaving.Stream.Index, arrived);
                }
            }
        }
    }

    private (StreamInput Stream, LineInput Line)? Find(StockLineRef line)
    {
        if (StreamOf(line.ItemNo, line.LocationCode) is not { } index)
        {
            return null;
        }

        var found = Streams[index].Lines.FirstOrDefault(l => l.Version == line.Version && l.LineNo == line.Line);
        return found is null ? null : (Streams[index], found);
    }

    private void BuildOrder(OrderInput order)
    {
        var state = order.State;
        var detail = state.Detail;
        BomOutputRole RoleOf(string item) => detail?.Outputs.FirstOrDefault(o => o.ItemNo == item)?.Role ?? BomOutputRole.CoProduct;
        decimal WeightOf(string item) => detail?.Outputs.FirstOrDefault(o => o.ItemNo == item)?.Weight is { } w && w > 0m ? w : 1m;
        string? ComponentOf(string item) => detail?.Outputs.FirstOrDefault(o => o.ItemNo == item)?.ReturnsComponent;

        // The cost lines to the period's end; a member consumption of the period is a term.
        var reversals = new HashSet<(string, long, int)>();
        foreach (var output in state.Outputs.Where(o => o.Reversed && o.Date >= Start && o.Date <= End && o.ReversedOn is { } on && on >= Start && on <= End))
        {
            reversals.Add((output.ItemNo, output.Version, output.Line));
        }

        // What the output reversals left on the order is not in its pool, as in the costing worker's (#910); a cycle output's
        // reversal keeps the rules below.
        var costLines = OutputReversals.Link(state.Lines, state.Outputs);
        var taken = OutputReversals.Taken(costLines, state.Outputs);
        var components = new Dictionary<string, (decimal Quantity, Lin Value)>(StringComparer.Ordinal);
        foreach (var line in costLines)
        {
            if (OutputReversals.IsApart(line, taken))
            {
                continue;
            }

            if (line.Date > End || line.Kind == ProductionPostingKind.Output || line.Key.StartsWith(CycleSettlement.DifferenceKeyPrefix, StringComparison.Ordinal))
            {
                if (line.Key.StartsWith(CycleSettlement.DifferenceKeyPrefix, StringComparison.Ordinal) && line.Date >= Start && line.Date <= End)
                {
                    order.Difference -= ValueAt(line);
                }

                continue;
            }

            Lin value;
            int? stream = null;
            if (line.Stock is { } stock && line.Kind == ProductionPostingKind.Consumption && line.Date >= Start
                && StreamOf(stock.ItemNo, stock.LocationCode) is { } index && line.ItemNo is not null)
            {
                // An output reversal's take of this period cancels its output: neither enters the pool.
                if (line.Quantity == 0m && reversals.Count > 0 && Streams[index].Lines.Any(l => l.Version == stock.Version && l.LineNo == stock.Line && l.Line.Valuation == StockValuation.Fixed))
                {
                    continue;
                }

                stream = index;
                value = Lin.Term(index, Rational.Of(line.Quantity));
            }
            else
            {
                value = Lin.Of(ValueAt(line));
            }

            order.Lines.Add((line, ValueAt(line), stream));
            order.Pool.Add(value);
            if (line.Kind == ProductionPostingKind.Consumption && line.ItemNo is { } item)
            {
                var (q, v) = components.GetValueOrDefault(item, (0m, new Lin()));
                components[item] = (q + line.Quantity, v.Add(value));
            }
        }

        // The outputs to the period's end.
        var returnedBefore = new Dictionary<string, (decimal Quantity, decimal Value)>(StringComparer.Ordinal);
        var periodStart = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var output in state.Outputs.Where(o => (o.Date ?? DateOnly.MinValue) <= End).OrderBy(o => o.Date).ThenBy(o => o.Version).ThenBy(o => o.Line))
        {
            if (reversals.Contains((output.ItemNo, output.Version, output.Line)))
            {
                continue;
            }

            if (output.Reversed && output.ReversedOn is { } reversedOn && reversedOn <= End)
            {
                continue;
            }

            var role = RoleOf(output.ItemNo);
            var inPeriod = output.Date >= Start;
            var input = new OutputInput(output, role, WeightOf(output.ItemNo)) { OrderNo = order.OrderNo, IsCycle = output.Cycle || ((role == BomOutputRole.Returned || _actual is not null) && Cycle.Members.Contains(output.ItemNo)) };
            if (output.Stock is { } st)
            {
                input.Stream = StreamOf(st.ItemNo, st.LocationCode);
            }

            if (role == BomOutputRole.Returned && ComponentOf(output.ItemNo) is { } component)
            {
                var (bq, bv) = returnedBefore.GetValueOrDefault(component);
                if (inPeriod)
                {
                    var (cq, cv) = components.GetValueOrDefault(component, (0m, new Lin()));
                    input.Component = component;
                    input.ComponentQuantity = cq;
                    input.ComponentValue = cv;
                    input.ReturnedBefore = bq;
                    input.ReturnedValueBefore = bv;
                    // Cumulative over the order (V_oj ÷ q_oj): what the returned units to this one are worth, less what the
                    // earlier ones were given (their posted values before this period, their own terms in it).
                    var first = !periodStart.ContainsKey(component);
                    if (first)
                    {
                        periodStart[component] = bv;
                    }

                    input.Value = cq == 0m
                        ? new Lin()
                        : first
                            ? new Lin().Add(cv, Rational.Of(bq + output.Quantity) / Rational.Of(cq)).Add(Rational.Of(-bv))
                            : new Lin().Add(cv, Rational.Of(output.Quantity) / Rational.Of(cq));
                    order.Returned.Add(input);
                    order.Pool.Add(input.Value, new Rational(-1, 1));
                }
                else
                {
                    order.Subtracted += output.Posted;
                    order.Pool.Add(Rational.Of(-output.Posted));
                }

                returnedBefore[component] = (bq + output.Quantity, bv + output.Posted);
                continue;
            }

            if (role != BomOutputRole.CoProduct)
            {
                order.Subtracted += output.Posted;
                order.Pool.Add(Rational.Of(-output.Posted));
                continue;
            }

            if (!inPeriod)
            {
                var value = output.Cycle ? output.Posted : output.Attributed.Total;
                order.Subtracted += value;
                order.Pool.Add(Rational.Of(-value));
                continue;
            }

            order.Sharing.Add(input);
            if (!input.IsCycle)
            {
                order.HasOtherOutput = true;
            }
        }

        // The order as it stood at the period's end (a later close, progress or abnormal hour never changes the period).
        var (closedThen, progressThen, abnormal) = ProductionCosting.PeriodEnd(state, End, Decimals);

        // Abnormal loss is expensed to the abnormal-loss account by the costing worker, never capitalised: it leaves the pool
        // here as it leaves the shared cost there, so it is not counted twice.
        if (abnormal != 0m)
        {
            order.Subtracted += abnormal;
            order.Pool.Add(Rational.Of(-abnormal));
        }

        // D = Σ S of the period's sharing outputs + p × W_rem.
        var sn = order.Sharing.Aggregate(Rational.Zero, (a, o) => a + Rational.Of(o.Cost.Quantity * o.Weight));
        var remaining = 0m;
        if (!closedThen && detail is not null)
        {
            foreach (var o in detail.Outputs.Where(o => o.Role == BomOutputRole.CoProduct))
            {
                var done = state.Outputs.Where(x => x.ItemNo == o.ItemNo && (x.Date ?? DateOnly.MinValue) <= End && !(x.Reversed && x.ReversedOn is { } on && on <= End)).Sum(x => x.Quantity);
                remaining += Math.Max(0m, o.PlannedQuantity - done) * WeightOf(o.ItemNo);
            }
        }

        var progress = detail?.Sharing == ProductionSharing.EquivalentUnits ? progressThen : 1m;
        order.Denominator = sn + (Rational.Of(progress) * Rational.Of(remaining));
        foreach (var output in order.Sharing)
        {
            output.Value = order.Denominator.IsZero ? new Lin() : new Lin().Add(order.Pool, Rational.Of(output.Cost.Quantity * output.Weight) / order.Denominator);
        }

        decimal ValueAt(ProductionCostLine line) => line.Actual.Total - line.Deltas.Where(d => d.Date > End).Sum(d => d.Delta.Total);
    }

    /// <summary>The system matrix M and the known values k over the streams that did not drop out, in stream order.</summary>
    public (int[] Unknowns, Rational[,] M, Rational[] K) Matrix(Func<OutputInput, Rational?>? fixedValue = null)
    {
        var unknowns = Streams.Where(s => !s.Dropped).Select(s => s.Index).ToArray();
        var n = unknowns.Length;
        var m = new Rational[n, n];
        var k = new Rational[n];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                m[i, j] = Rational.Zero;
            }
        }

        for (var i = 0; i < n; i++)
        {
            var stream = Streams[unknowns[i]];
            var terms = Equation(stream, fixedValue);
            m[i, i] = Rational.Of(stream.Quantity);
            k[i] = stream.Known + terms.Const;
            foreach (var (t, coefficient) in terms.Coeff)
            {
                var j = Array.IndexOf(unknowns, t);
                if (j >= 0)
                {
                    m[i, j] -= coefficient;
                }
            }
        }

        return (unknowns, m, k);
    }

    /// <summary>A stream's terms; with fixed values, its cycle outputs are constants.</summary>
    public static Lin Equation(StreamInput stream, Func<OutputInput, Rational?>? fixedValue)
    {
        if (fixedValue is null)
        {
            return stream.Terms;
        }

        var terms = new Lin();
        foreach (var line in stream.Lines.Where(l => l.Role == Role.Member))
        {
            terms.Add(line.Source!.Value, Rational.Of(line.Quantity));
        }

        foreach (var line in stream.Lines.Where(l => l.Role == Role.CycleOutput))
        {
            terms.Add(fixedValue(line.Output!) ?? Rational.Zero);
        }

        return terms;
    }

    /// <summary>
    /// The input fingerprint (decision 74): the system itself (each stream's start, Q, K and terms, each cycle order's
    /// pool) and the basis. The settlement's own rows and notices never change it.
    /// </summary>
    public string Fingerprint(CycleBasis basis)
    {
        var text = new StringBuilder();
        text.Append(Cycle.Key).Append('|').Append(Period).Append('|').Append(basis).Append('|').Append(_previous).Append('\n');
        foreach (var stream in Streams)
        {
            text.Append(stream.Key).Append('|').Append(Plain(stream.StartQuantity)).Append('|').Append(Plain(stream.StartValue)).Append('+').Append(Plain(stream.Revaluations))
                .Append('|').Append(Plain(stream.Quantity)).Append('|').Append(stream.Known).Append('|').Append(Form(stream.Terms));
            foreach (var line in stream.Lines)
            {
                text.Append('|').Append(line.Version).Append('.').Append(line.LineNo).Append(':').Append(line.Role);
                if (line.Role is Role.External or Role.FixedExternal)
                {
                    text.Append('=').Append(Plain(InputValue(line)));
                }
            }

            text.Append('\n');
        }

        foreach (var order in Orders)
        {
            text.Append(order.OrderNo).Append('|').Append(Form(order.Pool)).Append('|').Append(order.Denominator);
            foreach (var output in order.Sharing.Concat(order.Returned))
            {
                text.Append('|').Append(output.Cost.Version).Append('.').Append(output.Cost.Line).Append(':').Append(output.IsCycle).Append(':').Append(Form(output.Value));
            }

            text.Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static string Form(Lin lin) =>
        lin.Const + ";" + string.Join(";", lin.Coeff.Select(c => c.Key.ToString(CultureInfo.InvariantCulture) + "*" + c.Value));

    private static string Plain(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);
}

/// <summary>The rows the cycle settlement keeps besides the contract's (docs/specs/manufacturing.md, M3b).</summary>
public static class CycleSettlementStreams
{
    /// <summary>The settlement's change of one member stream line: <c>cost-cycle-line/{company}:{item}:{location}:{version}:{line}</c>.</summary>
    public const string LineCategory = "inventory.cost-cycle-line";

    /// <summary>The cycle orders of a member and period: <c>cost-cycle-order-directory/{company}:{member}:{period}</c>.</summary>
    public const string OrderDirectoryCategory = "inventory.cost-cycle-order-directory";

    /// <summary>The settlements of a company: <c>cost-cycle-directory/{company}</c>.</summary>
    public const string CycleDirectoryCategory = "inventory.cost-cycle-directory";

    /// <summary>The cycle settlement events of a cycle: <c>cost-cycle-log/{company}:{key}</c>.</summary>
    public const string LogCategory = "inventory.cost-cycle-log";

    /// <summary>The production graph rows of a company: <c>production-graph-directory/{company}</c>.</summary>
    public const string GraphDirectoryCategory = "manufacturing.production-graph-directory";

    /// <summary>A line's change.</summary>
    public static StreamId Line(CompanyId company, string item, string location, long version, int line) =>
        StreamId.For(LineCategory, string.Create(CultureInfo.InvariantCulture, $"{company.Value:D}:{item}:{location}:{version}:{line}"));

    /// <summary>The directory of a member's cycle orders in a period.</summary>
    public static StreamId OrderDirectory(CompanyId company, string member, string period) =>
        StreamId.For(OrderDirectoryCategory, $"{company.Value:D}:{member}:{period}");

    /// <summary>The directory of the company's settlements.</summary>
    public static StreamId CycleDirectory(CompanyId company) => StreamId.For(CycleDirectoryCategory, $"{company.Value:D}");

    /// <summary>The settlement events of a cycle.</summary>
    public static StreamId Log(CompanyId company, string key) => StreamId.For(LogCategory, $"{company.Value:D}:{key}");

    /// <summary>The directory of the company's production graph rows.</summary>
    public static StreamId GraphDirectory(CompanyId company) => StreamId.For(GraphDirectoryCategory, $"{company.Value:D}");

    /// <summary>The group of a cost-cycle-order row: its key without the order.</summary>
    internal static string? OrderGroup(StreamId record) =>
        record.Key.LastIndexOf(':') is var at and > 0 ? record.Key[..at] : null;

    /// <summary>The company part of a key.</summary>
    internal static string? CompanyGroup(StreamId record) =>
        record.Key.IndexOf(':', StringComparison.Ordinal) is var at and > 0 ? record.Key[..at] : null;
}

/// <summary>The settlement's cumulative change of one member stream line (its current actual = as costed + this).</summary>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Version">The movement row.</param>
/// <param name="Line">The line.</param>
/// <param name="Delta">The change.</param>
[Label("en", "Stock line in a production cycle"), Label("et", "Laoliikumise rida tootmistsüklis")]
public sealed record CostCycleLineState(string ItemNo, string LocationCode, long Version, int Line, decimal Delta);

/// <summary>The cycle settlement log of a cycle (the stream <see cref="CostCycleSettled"/> is emitted on).</summary>
/// <param name="Count">The settlements committed.</param>
public sealed record CostCycleLogState(int Count)
{
    internal static CostCycleLogState? Fold(CostCycleLogState? state, Event e) =>
        e is CostCycleSettled ? new CostCycleLogState((state?.Count ?? 0) + 1) : state;
}
