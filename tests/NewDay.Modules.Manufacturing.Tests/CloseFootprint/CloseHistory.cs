using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.CloseFootprint;

/// <summary>One step of a random production history (#809 F2). <c>A</c> and <c>B</c> pick what it acts on; <c>Days</c> moves the date first.</summary>
public sealed record HistoryStep(HistoryOp Op, int A, int B, int Days);

/// <summary>What a step does. A step that cannot apply is refused or does nothing: it is part of the history either way.</summary>
public enum HistoryOp
{
    NewTable,
    NewKit,
    NewPainting,
    Consume,
    Time,
    Output,
    Close,
    Reopen,
    Cancel,
    Reverse,
    SubcontractReceipt,
    SubcontractInvoice,
    SubcontractCredit,
    PriceDifference,
    Charge,
    ToggleCosting,
    ToggleProduction,
    CostOneRow,
    CostOneNotice,
    SettleVariances,
    PeriodEndPass,
    ClosePeriod,
}

/// <summary>Runs a random history: standard, actual-cost and subcontracted orders over November 2026 to February 2027.</summary>
internal sealed class CloseHistory
{
    private readonly List<(string No, string Item)> _orders = [];
    private readonly List<string> _postings = [];
    private readonly List<string> _receipts = [];
    private readonly List<string> _invoices = [];
    private readonly List<string> _purchaseOrders = [];
    private readonly string _resinReceipt;
    private DateOnly _today = Nov(2);
    private DateOnly _openMonth = Nov1;
    private int _documents;

    private CloseHistory(ManufacturingHarness h)
    {
        H = h;
        _resinReceipt = Movement(h.Kernel, R, Plant, 1)!.DocumentNo;
    }

    public ManufacturingHarness H { get; }

    /// <summary>The givens on top of G-STOCK: V4, the late-cost rule 2, and tables at the painter.</summary>
    public static Command[] HistoryGivens() => [CreateV4(), LateCostRule(2, Nov(1)), StockIn(Nov(1), SubV3, RLine(T, 30m, null, lot: "T-0"))];

    public static readonly Gen<HistoryStep[]> Steps = Gen.Select(
        Gen.Frequency(
            (3, Gen.Const(HistoryOp.NewTable)),
            (2, Gen.Const(HistoryOp.NewKit)),
            (2, Gen.Const(HistoryOp.NewPainting)),
            (6, Gen.Const(HistoryOp.Consume)),
            (3, Gen.Const(HistoryOp.Time)),
            (6, Gen.Const(HistoryOp.Output)),
            (7, Gen.Const(HistoryOp.Close)),
            (3, Gen.Const(HistoryOp.Reopen)),
            (1, Gen.Const(HistoryOp.Cancel)),
            (2, Gen.Const(HistoryOp.Reverse)),
            (3, Gen.Const(HistoryOp.SubcontractReceipt)),
            (3, Gen.Const(HistoryOp.SubcontractInvoice)),
            (1, Gen.Const(HistoryOp.SubcontractCredit)),
            (3, Gen.Const(HistoryOp.PriceDifference)),
            (3, Gen.Const(HistoryOp.Charge)),
            (2, Gen.Const(HistoryOp.ToggleCosting)),
            (4, Gen.Const(HistoryOp.ToggleProduction)),
            (3, Gen.Const(HistoryOp.CostOneRow)),
            (3, Gen.Const(HistoryOp.CostOneNotice)),
            (3, Gen.Const(HistoryOp.SettleVariances)),
            (1, Gen.Const(HistoryOp.PeriodEndPass)),
            (2, Gen.Const(HistoryOp.ClosePeriod))),
        Gen.Int[0, 999],
        Gen.Int[0, 999],
        Gen.Frequency((6, Gen.Int[0, 1]), (2, Gen.Int[2, 6]), (1, Gen.Int[10, 25])),
        (op, a, b, days) => new HistoryStep(op, a, b, days)).Array[20, 60];

    public static CloseHistory Begin() => new(NewHarness(HistoryGivens()));

    /// <summary>Runs one step; returns the month, the oracle's blockers just before and the result of a <c>period.close</c>, else null.</summary>
    public (DateOnly Month, string[] Expected, ExecutionResult Result)? Apply(HistoryStep step)
    {
        var next = _today.AddDays(step.Days);
        _today = next <= Feb(20) ? next : _today;
        if (_orders.Count == 0)
        {
            NewOrder(T);
        }

        var target = _orders[step.A % _orders.Count];
        switch (step.Op)
        {
            case HistoryOp.NewTable:
                NewOrder(T);
                break;
            case HistoryOp.NewKit:
                NewOrder(K);
                break;
            case HistoryOp.NewPainting:
                var painting = NewOrder(Tp);
                var po = PoNo(H.Run(SubcontractPo(V3, _today, M4PendingMembers.SubcontractLine(painting, 10, 2m, 12.50m))));
                H.Run(IssuePo(po));
                _purchaseOrders.Add(po);
                break;
            case HistoryOp.Consume:
                Post(Consume(target.No, _today, target.Item switch
                {
                    Tp => new ProductionConsumptionLine(1m, ComponentLineNo: 1, LocationCode: SubV3, Lot: "T-0"),
                    K => step.B % 2 == 0 ? Comp(1, 5m) : Comp(2, 0.5m, lot: "L-R1"),
                    _ => step.B % 2 == 0 ? Comp(2, 8m) : Comp(3, 0.5m, lot: "L-R1"),
                }));
                break;
            case HistoryOp.Time:
                Post(Time(target.No, _today, Op(20, 0.5m)));
                break;
            case HistoryOp.Output:
                Post(Output(target.No, _today, 1m, lot: target.Item switch { K => null, Tp => "TP-1", _ => "T-1" }));
                break;
            case HistoryOp.Close:
                H.Execute(CloseOrder(target.No, _today));
                break;
            case HistoryOp.Reopen:
                H.Execute(ReopenOrder(target.No, _today));
                break;
            case HistoryOp.Cancel:
                H.Execute(new CancelProductionOrder(Id(), target.No));
                break;
            case HistoryOp.Reverse when _postings.Count > 0:
                H.Execute(ReversePosting(_postings[^((step.B % Math.Min(4, _postings.Count)) + 1)], _today));
                break;
            case HistoryOp.SubcontractReceipt when _purchaseOrders.Count > 0:
                if (H.Execute(Gr6(_purchaseOrders[step.A % _purchaseOrders.Count], _today, 1m)) is { Committed: true } received)
                {
                    _receipts.Add(GrNo(received));
                }

                break;
            case HistoryOp.SubcontractInvoice when _receipts.Count > 0:
                if (H.Execute(SubInvoice(_receipts[step.A % _receipts.Count], Late(step.B), 1m, step.B % 2 == 0 ? 13.00m : 12.00m)) is { Committed: true } invoiced)
                {
                    _invoices.Add(PiNo(invoiced));
                }

                break;
            case HistoryOp.SubcontractCredit when _invoices.Count > 0:
                H.Execute(CreditOf(_invoices[step.A % _invoices.Count], _today));
                break;
            case HistoryOp.PriceDifference:
                H.Execute(MatchInvoice(V1, $"R-{++_documents}", Late(step.B), _resinReceipt, 1, 1m, 8.00m + (((step.B % 9) + 1) * 0.25m)));
                break;
            case HistoryOp.Charge:
                H.Execute(ChargeInvoice(V4, $"V4-{++_documents}", Late(step.B), _resinReceipt, 1, 1.00m + (step.A % 20)));
                break;
            case HistoryOp.ToggleCosting when H.CostingStopped:
                H.StartCosting();
                break;
            case HistoryOp.ToggleCosting:
                H.StopCosting();
                break;
            case HistoryOp.ToggleProduction when H.ProductionStopped:
                H.StartProduction();
                break;
            case HistoryOp.ToggleProduction:
                H.StopProduction();
                break;
            case HistoryOp.CostOneRow:
                var row = (CostOf(H.Kernel, target.No)?.Position ?? 0L) + 1;
                H.Execute(new AdjustProductionCost(Id(), target.No, row, row));
                break;
            case HistoryOp.CostOneNotice:
                // Not a notice of a stock line the order has yet to cost: the worker takes the row first, and by hand
                // production.adjust-cost throws instead of refusing (reported with #809; not this issue's behaviour).
                var inboxes = new Scan(H.Kernel.Streams()).Orders
                    .Where(o => o.Notices.MinBy(n => n.N) is { } first && !o.Rows.SelectMany(r => r.StockLines).OfType<StockLineRef>().Any(s =>
                        first.Source == $"stock:{s.ItemNo}:{s.LocationCode}" && first.Lines.Any(l => l.Version == s.Version && l.Line == s.Line)))
                    .ToArray();
                if (inboxes.Length > 0)
                {
                    var pending = inboxes[step.A % inboxes.Length];
                    var n = pending.Notices.Min(x => x.N);
                    H.Execute(new AdjustProductionCost(Id(), pending.Order.No, Sources: new CostNoticeRun(n, n)));
                }

                break;
            case HistoryOp.SettleVariances:
                var unsettled = new Scan(H.Kernel.Streams()).Orders.Where(o => o.UnsettledMonth(Feb(1)) is not null).ToArray();
                if (unsettled.Length > 0)
                {
                    var settle = unsettled[step.A % unsettled.Length];
                    H.Execute(SettleVariances(settle.Order.No, settle.UnsettledMonth(Feb(1))!.Value));
                }

                break;
            case HistoryOp.PeriodEndPass:
                H.SettleEndedPeriods(_today);
                break;
            case HistoryOp.ClosePeriod when _openMonth < Feb(1):
                var month = _openMonth;
                var expected = new Scan(H.Kernel.Streams()).Blockers(month);
                var result = H.Execute(new ClosePeriod(Id(), month));
                if (result.Committed)
                {
                    _openMonth = month.AddMonths(1);
                    _today = _today < _openMonth ? _openMonth : _today;
                }

                return (month, expected, result);
        }

        return null;
    }

    private string NewOrder(string item)
    {
        var no = OrderNo(H.Run(CreateOrder(item, 2m, _today)));
        H.Run(Release(no, _today));
        _orders.Add((no, item));
        return no;
    }

    private void Post(Command command)
    {
        if (H.Execute(command) is { Committed: true } posted)
        {
            _postings.Add(PostingNo(posted));
        }
    }

    /// <summary>Today, or for every third invoice the last day of the oldest open month if that is past: a late document.</summary>
    private DateOnly Late(int pick) => pick % 3 == 0 && EndOf(_openMonth) < _today ? EndOf(_openMonth) : _today;
}
