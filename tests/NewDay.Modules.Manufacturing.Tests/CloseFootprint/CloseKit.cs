using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.CloseFootprint;

/// <summary>
/// Shared kit of #809 / #772 (the production part of <c>period.close</c> and <c>year-end.close</c> reads only open and not
/// yet costed orders, docs/specs/manufacturing.md "The period close"): the production blockers as comparable text, the
/// full-scan oracle that looks at every order ever created from public state only, and the names a close touched. No test
/// here names the internal summary rows the change adds.
/// </summary>
internal static class CloseKit
{
    public const string CostPending = "production.cost-pending";
    public const string VarianceUnsettled = "production.variance-unsettled";

    public static readonly DateOnly[] Months = [new(2026, 11, 1), new(2026, 12, 1), new(2027, 1, 1), new(2027, 2, 1), new(2027, 3, 1)];

    private static readonly string[] Codes = [CostPending, VarianceUnsettled];

    public static DateOnly EndOf(DateOnly start) => start.AddMonths(1).AddDays(-1);

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Month(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // --- blockers as text -------------------------------------------------------------------------------------------------

    /// <summary>A cost-pending blocker of <paramref name="order"/> from <paramref name="date"/>.</summary>
    public static string Cost(string order, DateOnly date) => $"{CostPending} {order} {Day(date)} -> production.adjust-cost";

    /// <summary>A variance-unsettled blocker of <paramref name="order"/> for <paramref name="period"/>.</summary>
    public static string Variance(string order, DateOnly period) => $"{VarianceUnsettled} {order} {Month(period)} -> production.settle-variances";

    private static string Text(TypedError error)
    {
        Assert.Equal("start", error.Field);
        Assert.Equal(error.Code == CostPending ? ["date", "order"] : new[] { "order", "period" }, error.Args!.Keys.Order(StringComparer.Ordinal).ToArray());
        return $"{error.Code} {error.Args["order"]} {error.Args[error.Code == CostPending ? "date" : "period"]} -> {error.Suggestion?.Command}";
    }

    /// <summary>The two production blockers of a slot answer, checked for severity and subject, in the close's order (code, subject).</summary>
    public static string[] Texts(IEnumerable<CloseBlocker> blockers) =>
    [
        .. blockers.Where(b => Codes.Contains(b.Error.Code))
            .OrderBy(b => b.Error.Code, StringComparer.Ordinal).ThenBy(b => b.Subject, StringComparer.Ordinal)
            .Select(b =>
            {
                Assert.Equal(CloseBlockerSeverity.Hard, b.Severity);
                Assert.Equal(b.Error.Args!["order"], b.Subject);
                return Text(b.Error);
            }),
    ];

    /// <summary>The two production blockers of a close's refusal, in the order it lists them.</summary>
    public static string[] Texts(ExecutionResult close) => [.. close.Errors.Where(e => Codes.Contains(e.Code)).Select(Text)];

    /// <summary>Asks the slot directly for a month, whether or not the period is open.</summary>
    public static string[] Blockers(InMemoryKernel kernel, DateOnly start) =>
        Texts(kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(PeriodSlots.CloseBlockers, new CloseBlockersRequest(Company, start, EndOf(start))), Ct).GetAwaiter().GetResult());

    // --- the oracle -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Every order of the company with every movement row, every notice of its inbox, its cost stream and its settlements,
    /// read from the streams themselves: no index, no directory, no pending row, not even the inbox's
    /// <c>pendingMinDate</c>.
    /// </summary>
    public sealed class Scan
    {
        private readonly List<OrderFacts> _orders = [];

        public Scan(IReadOnlyDictionary<StreamId, StreamSnapshot> streams)
        {
            var rows = streams.Values.Select(s => s.State).OfType<ProductionMovementRow>().ToLookup(r => r.OrderNo, StringComparer.Ordinal);
            var notices = streams.Values.Select(s => s.State).OfType<CostNoticeState>().ToLookup(n => n.Target, StringComparer.Ordinal);
            var standard = streams.Values.Select(s => s.State).OfType<ItemState>().Where(i => i.CostingMethod == CostingMethod.Standard).Select(i => i.No).ToHashSet(StringComparer.Ordinal);
            T? State<T>(StreamId id)
                where T : class => streams.TryGetValue(id, out var s) ? s.State as T : null;

            foreach (var order in streams.Values.Select(s => s.State).OfType<ProductionOrderState>().OrderBy(o => o.No, StringComparer.Ordinal))
            {
                var target = InventoryM2Streams.ProductionTarget(order.No);
                var cost = State<ProductionCostState>(ProductionStreams.Cost(Company, order.No)) ?? State<ProductionCostState>(ProductionStreams.LegacyCost(Company, order.No));
                var applied = State<CostInboxState>(InventoryM2Streams.CostInbox(Company, target))?.Applied ?? 0L;
                _orders.Add(new OrderFacts(
                    order,
                    standard.Contains(order.ItemNo),
                    cost,
                    // Release, change and progress rows carry no cost (docs/system Modules.Manufacturing, "Close blockers").
                    [.. rows[order.No].Where(r => r.Version > (cost?.Position ?? 0L) && r.Kind is not (ProductionMovementKind.Release or ProductionMovementKind.Change or ProductionMovementKind.Progress)).OrderBy(r => r.Version)],
                    [.. notices[target].Where(n => n.N > applied)],
                    State<ProductionVarianceState>(ProductionStreamsM2.Variance(Company, order.No))?.Settlements ?? []));
            }
        }

        public IReadOnlyList<OrderFacts> Orders => _orders;

        /// <summary>A failure's message: both lists and what the streams say of the orders only one of them names.</summary>
        public string Difference(DateOnly month, string[] expected, string[] actual)
        {
            var orders = expected.Except(actual).Concat(actual.Except(expected)).Select(b => b.Split(' ')[1]).ToHashSet(StringComparer.Ordinal);
            var facts = _orders.Where(o => orders.Contains(o.Order.No)).Select(o => Json(new
            {
                o.Order.No,
                o.Order.ItemNo,
                o.Order.Status,
                Unprocessed = o.Rows.Select(r => new { r.Version, r.Kind, r.PostingDate }),
                Notices = o.Notices.Select(n => new { n.N, n.Date }),
                o.Cost?.Position,
                o.Cost?.Marks,
                Outputs = o.Cost?.Outputs.Select(x => new { x.Version, x.Date, x.Reversed, x.ReversedOn, Standard = x.StandardCredit?.Total }),
                Settlements = o.Settlements.Select(s => new { s.Period, s.Fingerprint }),
            }));
            return $"the blockers of {Month(month)} are [{string.Join("; ", actual)}], the scan of every order gives [{string.Join("; ", expected)}]: {string.Join(" ", facts)}";
        }

        /// <summary>The blockers of the period starting <paramref name="start"/>, by code then order.</summary>
        public string[] Blockers(DateOnly start) =>
        [
            .. _orders.Where(o => o.PendingDate is { } d && d <= EndOf(start)).Select(o => Cost(o.Order.No, o.PendingDate!.Value)),
            .. _orders.Select(o => (o.Order.No, Period: o.UnsettledMonth(start))).Where(o => o.Period is not null).Select(o => Variance(o.No, o.Period!.Value)),
        ];
    }

    /// <summary>What the oracle knows of one order.</summary>
    public sealed record OrderFacts(
        ProductionOrderState Order,
        bool Standard,
        ProductionCostState? Cost,
        IReadOnlyList<ProductionMovementRow> Rows,
        IReadOnlyList<CostNoticeState> Notices,
        IReadOnlyList<ProductionVarianceSettlement> Settlements)
    {
        /// <summary>The earlier of the first unprocessed cost row's date and the earliest unapplied notice's; null when caught up.</summary>
        public DateOnly? PendingDate => Rows.Take(1).Select(r => r.PostingDate).Concat(Notices.Select(n => n.Date)).Select(d => (DateOnly?)d).Min();

        /// <summary>
        /// The oldest month up to <paramref name="last"/> whose fingerprint (the last row and notice dated up to its end) is
        /// not the one the last settlement of a month up to it recorded. Only a standard order has variances, from the month of
        /// its first standard output or its close on (*Variances*: "the standard outputs dated by p's end"; MF105 for an
        /// order closed with no good output).
        /// </summary>
        public DateOnly? UnsettledMonth(DateOnly last)
        {
            if (!Standard || Cost is null)
            {
                return null;
            }

            var from = Cost.Outputs.Where(o => o.StandardCredit is not null).Select(o => o.Date).Append(Cost.ClosedOn).Min();
            return Cost.Marks.Select(m => m.Period).Where(m => m <= last && from <= EndOf(m)).Distinct().Order()
                .Where(m => ProductionVariances.Fingerprint(Cost, m)
                    != Settlements.Where(s => s.Period <= m).OrderBy(s => s.Period).LastOrDefault()?.Fingerprint)
                .Select(m => (DateOnly?)m)
                .FirstOrDefault();
        }
    }

    // --- checks on a harness ------------------------------------------------------------------------------------------------

    /// <summary>
    /// The production blockers of a month are exactly <paramref name="expected"/>: by the slot, by the simulated
    /// <c>period.close</c> (which is refused when there are any) and by the oracle.
    /// </summary>
    public static void AssertBlocks(ManufacturingHarness h, DateOnly month, params string[] expected)
    {
        var close = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), month)));
        Assert.Equal(expected, Texts(close));
        Assert.Equal(expected, Blockers(h.Kernel, month));
        Assert.Equal(expected, new Scan(h.Kernel.Streams()).Blockers(month));
        if (expected.Length > 0)
        {
            Assert.False(close.Succeeded);
            Assert.Equal(PeriodErrorCodes.CloseBlocked, close.Errors[0].Code);
        }
    }

    /// <summary>Simulates, then executes the month's close; both commit with the same events.</summary>
    public static ExecutionResult Close(ManufacturingHarness h, DateOnly month)
    {
        Assert.Empty(new Scan(h.Kernel.Streams()).Blockers(month));
        var result = h.RunSimulated(new ClosePeriod(Id(), month));
        Assert.Single(Emitted<PeriodClosed>(result));
        return result;
    }

    // --- names --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The names the simulated close of <paramref name="month"/> touched that belong to <paramref name="order"/>: the order's
    /// number is a segment of the key. A shared row that lists it is not one of them.
    /// </summary>
    public static string[] NamesOf(ManufacturingHarness h, DateOnly month, string order)
    {
        var close = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), month)));
        Assert.True(close.Succeeded, $"The close must be accepted: {Json(close.Errors)}");
        return [.. PageKit.Sorted(PageKit.Names(close).Where(n => n.Key.Split(':').Contains(order)))];
    }
}
