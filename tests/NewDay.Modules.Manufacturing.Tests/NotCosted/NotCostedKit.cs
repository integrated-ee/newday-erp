using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.NotCosted;

/// <summary>
/// Shared kit of #814: <c>production.adjust-cost</c> given by hand with <c>sources</c> for a cost notice that names a posting
/// the order has not costed yet is refused with a typed error, where it used to throw. The error is written here as literals:
/// the tests fix the contract, not the constant that will declare it.
/// </summary>
internal static class NotCostedKit
{
    /// <summary>
    /// The refusal's code. Not <c>production.source-pending</c>: that one refuses postings until earlier notices are applied,
    /// and its shipped texts say so; this one refuses notices until their postings are costed.
    /// </summary>
    public const string Code = "production.posting-not-costed";

    /// <summary>The notice run of the command (the form's "Notice run"): all of it is refused.</summary>
    public const string Field = "sources";

    /// <summary>The rule Inventory's <c>cost.adjust</c> names when it refuses a notice of a movement not costed yet.</summary>
    public const string Rule = "source-costed";

    /// <summary>The next command: the same one without <c>sources</c>, which costs the order's own postings, one date at a time.</summary>
    public const string NextCommand = "production.adjust-cost";

    // --- commands ---------------------------------------------------------------------------------------------------------

    /// <summary>What a person or an agent sends for the notices <paramref name="from"/> to <paramref name="to"/> of the order's inbox.</summary>
    public static AdjustProductionCost Notices(string order, long from, long to) => new(Id(), order, Sources: new CostNoticeRun(from, to));

    /// <summary>What the refusal suggests: the order's own postings, the next date's batch.</summary>
    public static AdjustProductionCost OwnPostings(string order) => new(Id(), order);

    // --- the state of the issue ---------------------------------------------------------------------------------------------

    /// <summary>A released K order of 10 from 2 Nov.</summary>
    public static string NewKitOrder(ManufacturingHarness h)
    {
        var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        return order;
    }

    /// <summary>
    /// The issue's steps: the production costing worker is stopped, a K order of 10 consumes SCREW 100 and RESIN 5 of lot L-R1
    /// on 3 Nov, and RESIN's own costing, still running, finds the lot cost 8.00 and not the provisional 8.50, so it sends the
    /// order notice 1 of −2.50. The order has costed nothing yet.
    /// </summary>
    public static (string Order, string Posting) ConsumeBehindTheWorker(ManufacturingHarness h)
    {
        h.StopProduction();
        var order = NewKitOrder(h);
        var posting = PostingNo(h.Run(Consume(order, Nov(3), Comp(1, 100m), Comp(2, 5m, lot: "L-R1"))));

        var notice = NoticeOf(h, order, 1);
        Assert.Equal(($"stock:{R}:{Plant}", Nov(3), -2.50m), (notice.Source, notice.Date, Assert.Single(notice.Lines).Delta.Total));
        Assert.Null(CostOf(h.Kernel, order));
        return (order, posting);
    }

    // --- reading ------------------------------------------------------------------------------------------------------------

    public static CostNoticeState NoticeOf(ManufacturingHarness h, string order, long n) =>
        h.Kernel.State<CostNoticeState>(InventoryM2Streams.CostNotice(Company, InventoryM2Streams.ProductionTarget(order), n))
            ?? throw new Xunit.Sdk.XunitException($"{order} has no notice {n}.");

    /// <summary>How many notices the order's inbox holds, applied or not.</summary>
    public static long NoticesSent(ManufacturingHarness h, string order) =>
        h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(order)))?.Counter ?? 0L;

    /// <summary>The log, the journal, the numbers and every stream's state and version.</summary>
    public static string Everything(InMemoryKernel kernel) => Json(new
    {
        footprint = Footprint(kernel),
        streams = kernel.Streams().Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray(),
    });

    /// <summary>
    /// The oracle: the order's postings that <paramref name="notice"/> names and that are not costed yet, from the movement
    /// rows after the cost's position. A stock notice names the item and location in its source and the stock line in its lines.
    /// </summary>
    public static ProductionMovementRow[] NotCostedOf(OrderFacts order, CostNoticeState notice) =>
    [
        .. order.Rows.Where(r => r.StockLines.OfType<StockLineRef>().Any(s =>
            notice.Source == $"stock:{s.ItemNo}:{s.LocationCode}" && notice.Lines.Any(l => l.Version == s.Version && l.Line == s.Line))),
    ];

    // --- the refusal --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The whole typed error: code, field, rule, the next command, and the args <c>order</c>, <c>posting</c> (the document no.
    /// of the posting that is not costed) and <c>notice</c> (the number of the notice that names it).
    /// </summary>
    /// <param name="error">The error.</param>
    /// <param name="order">The order.</param>
    /// <param name="notice">The first notice of the run that waits.</param>
    /// <param name="postings">The uncosted postings that notice names; the error names one of them.</param>
    public static void AssertNotCosted(TypedError error, string order, long notice, params string[] postings)
    {
        Assert.Equal((Code, Field, Rule), (error.Code, error.Field, error.Rule));
        Assert.Equal((order, notice.ToString(CultureInfo.InvariantCulture)), (Arg(error, "order"), Arg(error, "notice")));
        Assert.Contains(Arg(error, "posting"), postings);
        Assert.Contains(order, error.Message, StringComparison.Ordinal);
        Assert.Contains(Arg(error, "posting"), error.Message, StringComparison.Ordinal);
        Assert.Equal(NextCommand, error.Suggestion?.Command);
        Assert.False(string.IsNullOrWhiteSpace(error.Suggestion!.Reason));
    }

    /// <summary>
    /// Simulates, then executes <paramref name="command"/>: both are refused with this one error, neither writes anything or
    /// draws a number, and neither reads what a cost command may not (MF165: no order, no posting, no stock).
    /// </summary>
    public static TypedError AssertRefused(ManufacturingHarness h, AdjustProductionCost command, string posting, long notice, CommandContext? context = null) =>
        AssertRefused(h, command, [posting], notice, context);

    /// <summary>As above, where the notice may name several postings that are not costed.</summary>
    public static TypedError AssertRefused(ManufacturingHarness h, AdjustProductionCost command, string[] postings, long notice, CommandContext? context = null)
    {
        var before = Everything(h.Kernel);
        var simulated = h.Kernel.Simulate(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, Everything(h.Kernel));
        var executed = h.Kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, Everything(h.Kernel));

        Assert.False(executed.Committed);
        Assert.Equal(Describe(simulated), Describe(executed));
        var error = Assert.Single(executed.Errors);
        AssertNotCosted(error, command.OrderNo, notice, postings);

        var forbidden = simulated.Steps.Concat(executed.Steps).SelectMany(s => s.Reads).Select(r => r.Stream)
            .Where(s => ManufacturingHarness.CostForbidden.Contains(s.Category)).Select(s => s.ToString()).Distinct().ToArray();
        Assert.True(forbidden.Length == 0, $"The refusal read {string.Join(", ", forbidden)} (MF165).");
        return error;
    }
}
