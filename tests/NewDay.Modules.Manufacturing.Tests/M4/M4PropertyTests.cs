using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The invariants M4 touches ("Invariants (property-tested)"), over generated subcontract histories of MO-6 (G-SUB):
/// receipts of 1–2 units with or without <c>forUnit</c>, their reversals, invoices at prices around the receipt price,
/// credit memos, outputs of TP, close and reopen, the workers stopped and started at random points.
/// <list type="bullet">
/// <item><b>GRNI = receipts not invoiced, with subcontract lines</b>: V3's GRNI = −Σ value of receipts neither reversed nor
/// invoiced, at every commit.</item>
/// <item><b>WIP = cost charged not yet recognised</b>: MO-6's production-referenced WIP = consumption + Σ live receipt values
/// + Σ live invoice differences − Σ standard credits − Σ settled variances, at every commit; the cost stream's charged
/// equals the model whenever the workers are caught up.</item>
/// <item><b>Variances add up</b>: after the close, WIP is 0, Σ variance and loss postings = charged − standard credits, and
/// the subcontracting variance = subcontract cost − 12.00 × output.</item>
/// <item><b>Op done</b> = Σ live receipt quantities; a receipt or reversal on a closed order is refused
/// <c>production.order-closed</c> and changes nothing.</item>
/// <item><b>The kernel harness</b>: every committing receipt, reversal, invoice and credit memo is simulated first and the
/// simulation equals the execution and writes nothing; replay rebuilds identical state; running the workers again changes
/// nothing; the values do not depend on when the workers ran.</item>
/// </list>
/// Coverage does not depend on CsCheck's seed (as R9, erratum E6): a scripted history that commits every kind runs first.
/// </summary>
public sealed class M4PropertyTests
{
    private const int Iterations = 12;

    private enum Kind
    {
        Receive,
        Reverse,
        Invoice,
        Credit,
        Output,
        ToggleWorkers,
        CloseOrReopen,
        RefusedWhileClosed,
    }

    private const int Kinds = 8;

    private static readonly decimal[] Prices = [11.50m, 12.00m, 12.50m, 13.00m];

    private static readonly string?[] Units = [null, "TP-A", "TP-B"];

    private sealed record Receipt(string No, decimal Quantity, decimal Value)
    {
        public bool Reversed { get; set; }

        public bool EverInvoiced { get; set; }

        public string? Invoice { get; set; }
    }

    private sealed record Invoice(string No, Receipt Receipt, decimal Difference)
    {
        public bool Credited { get; set; }
    }

    private sealed class Script(ManufacturingHarness h, GSubDocs docs, bool honourStops, int[] committed)
    {
        private readonly List<Receipt> _receipts = [];
        private readonly List<Invoice> _invoices = [];
        private int _day;

        public ManufacturingHarness H { get; } = h;

        public GSubDocs Docs { get; } = docs;

        public int Outputs { get; private set; }

        public bool Closed { get; private set; }

        private DateOnly Next() => Nov(8).AddDays(_day++);

        private decimal Outstanding => 5m - _receipts.Where(r => !r.Reversed).Sum(r => r.Quantity);

        public decimal SubcontractCharged =>
            _receipts.Where(r => !r.Reversed).Sum(r => r.Value) + _invoices.Where(i => !i.Credited).Sum(i => i.Difference);

        public decimal Charged => ConsumedT + SubcontractCharged;

        public decimal NotInvoiced => _receipts.Where(r => !r.Reversed && r.Invoice is null).Sum(r => r.Value);

        public decimal Done => _receipts.Where(r => !r.Reversed).Sum(r => r.Quantity);

        public void Apply((int Kind, int Arg) step)
        {
            switch ((Kind)step.Kind)
            {
                case Kind.Receive when !Closed && Outstanding > 0m:
                    {
                        var quantity = Math.Min(Outstanding, (step.Arg % 2) + 1m);
                        var unit = Units[step.Arg / 2 % Units.Length];
                        var result = H.RunSimulated(Gr6(Docs.Po6!, Next(), quantity, unit is null ? null : TpLot(unit)));
                        _receipts.Add(new Receipt(GrNo(result), quantity, Round2(quantity * 12.50m)));
                        committed[(int)Kind.Receive]++;
                        break;
                    }

                case Kind.Reverse when !Closed && _receipts.LastOrDefault(r => !r.Reversed && !r.EverInvoiced) is { } receipt:
                    H.RunSimulated(ReverseReceipt(receipt.No, Next()));
                    receipt.Reversed = true;
                    committed[(int)Kind.Reverse]++;
                    break;
                case Kind.Invoice when _receipts.FirstOrDefault(r => !r.Reversed && r.Invoice is null) is { } receipt:
                    {
                        var price = Prices[step.Arg % Prices.Length];
                        var result = H.RunSimulated(SubInvoice(receipt.No, Next(), receipt.Quantity, price));
                        var invoice = new Invoice(PiNo(result), receipt, Round2(receipt.Quantity * price) - receipt.Value);
                        receipt.Invoice = invoice.No;
                        receipt.EverInvoiced = true;
                        _invoices.Add(invoice);
                        committed[(int)Kind.Invoice]++;
                        break;
                    }

                case Kind.Credit when _invoices.LastOrDefault(i => !i.Credited) is { } invoice:
                    H.RunSimulated(CreditOf(invoice.No, Next()));
                    invoice.Credited = true;
                    invoice.Receipt.Invoice = null;
                    committed[(int)Kind.Credit]++;
                    break;
                case Kind.Output when !Closed && Outputs < 5:
                    H.Run(Output(Docs.Mo6, Next(), 1m, lot: step.Arg % 2 == 0 ? "TP-A" : "TP-B"));
                    Outputs++;
                    committed[(int)Kind.Output]++;
                    break;
                case Kind.ToggleWorkers when honourStops:
                    if (H.CostingStopped)
                    {
                        H.Start();
                    }
                    else
                    {
                        H.Stop();
                    }

                    committed[(int)Kind.ToggleWorkers]++;
                    break;
                case Kind.CloseOrReopen:
                    H.Run(Closed ? ReopenOrder(Docs.Mo6, Next()) : CloseOrder(Docs.Mo6, Next()));
                    Closed = !Closed;
                    committed[(int)Kind.CloseOrReopen]++;
                    break;
                case Kind.RefusedWhileClosed when Closed:
                    {
                        // A receipt (when something is outstanding) or a reversal of a receipt never invoiced: refused
                        // production.order-closed, writing nothing (Refuse checks the footprint).
                        var receipt = _receipts.LastOrDefault(r => !r.Reversed && !r.EverInvoiced);
                        Command? command = (step.Arg % 2 == 0 || receipt is null) && Outstanding > 0m
                            ? Gr6(Docs.Po6!, Next(), 1m)
                            : receipt is not null ? ReverseReceipt(receipt.No, Next()) : null;
                        if (command is null)
                        {
                            break;
                        }

                        var refused = H.Refuse(command);
                        Assert.Contains(refused.Errors, e => e.Code == "production.order-closed");
                        committed[(int)Kind.RefusedWhileClosed]++;
                        break;
                    }
            }
        }

        public void Finish()
        {
            H.Start();
            if (!Closed)
            {
                H.Run(CloseOrder(Docs.Mo6, Next()));
                Closed = true;
            }
        }
    }

    private static Gen<(int, int)[]> Steps => Gen.Select(Gen.Int[0, Kinds - 1], Gen.Int[0, 5]).Array[4, 18];

    /// <summary>A history that commits every kind (scripted first, so coverage does not depend on the seed).</summary>
    private static readonly (int, int)[] Scripted =
    [
        ((int)Kind.Receive, 0), ((int)Kind.Receive, 3), ((int)Kind.Invoice, 3), ((int)Kind.Credit, 0), ((int)Kind.Reverse, 0),
        ((int)Kind.Output, 0), ((int)Kind.ToggleWorkers, 0), ((int)Kind.Receive, 2), ((int)Kind.ToggleWorkers, 0),
        ((int)Kind.CloseOrReopen, 0), ((int)Kind.RefusedWhileClosed, 0), ((int)Kind.Invoice, 0), ((int)Kind.CloseOrReopen, 0),
        ((int)Kind.Output, 1),
    ];

    private static Script RunScript((int, int)[] steps, int[] committed, bool honourStops = true, bool finish = true)
    {
        var (h, docs) = GSubHarness();
        var script = new Script(h, docs, honourStops, committed);
        foreach (var step in steps)
        {
            script.Apply(step);
            CheckAtEveryCommit(script);
        }

        if (finish)
        {
            script.Finish();
            CheckAtEveryCommit(script);
        }

        return script;
    }

    // --- checks -----------------------------------------------------------------------------------------------------------

    private static void CheckAtEveryCommit(Script s)
    {
        var kernel = s.H.Kernel;
        foreach (var entry in kernel.Journal)
        {
            Assert.True(entry.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount) == 0m, $"{entry.Entry.DocumentNo} does not balance.");
        }

        // GRNI = receipts not invoiced (with subcontract lines).
        Assert.Equal(-s.NotInvoiced, GrniV3(kernel));
        // WIP = cost charged − standard credits − settled variances, on the ledger, whatever the workers did.
        Assert.Equal(s.Charged - (79.47m * s.Outputs) - VariancesOf(kernel, s.Docs.Mo6), WipOf(kernel, s.Docs.Mo6));
        // Op 10 done = the live receipts.
        Assert.Equal(s.Done, Operation(kernel, s.Docs.Mo6, 10).DoneOf());
        if (!s.H.CostingStopped && !s.H.ProductionStopped)
        {
            Assert.Equal(s.Charged, CostOf(kernel, s.Docs.Mo6)!.Charged);
        }
    }

    private static void CheckAfterTheClose(Script s)
    {
        var kernel = s.H.Kernel;
        var cost = CostOf(kernel, s.Docs.Mo6)!;
        var lines = cost.Outputs.Where(o => !o.Reversed).ToArray();

        // The order totals are exact: WIP 0, Σ variance and loss postings = charged − standard credits.
        Assert.Equal(0m, WipOf(kernel, s.Docs.Mo6));
        Assert.Equal(s.Charged - (79.47m * s.Outputs), VariancesOf(kernel, s.Docs.Mo6));
        Assert.Equal(s.Charged, cost.Charged);
        Assert.Equal(s.Charged, lines.Sum(o => o.Attributed.Total) + cost.AbnormalLoss + (s.Outputs == 0 ? VariancesOf(kernel, s.Docs.Mo6) : 0m));

        // Per element, across output lines: MF95's "shared, total first" splits each line's share into elements by the
        // cumulative rule, so a cent may move between elements on every line (e.g. 3 × 4.17 = 12.51 against 12.50).
        // Coordinator's ruling: within 0.01 × the number of output lines.
        var tolerance = 0.01m * Math.Max(1, lines.Length);
        AssertWithin(s.SubcontractCharged - (12.00m * s.Outputs), ByOrder(kernel, SubcontractingVariance, s.Docs.Mo6), tolerance);
        if (s.Outputs > 0)
        {
            AssertWithin(s.SubcontractCharged, lines.Sum(o => o.Attributed.Subcontracting), tolerance);
        }

        foreach (var line in lines)
        {
            Assert.Equal(line.Attributed.Total - line.StandardCredit!.Total, line.Variances.Sum(v => v.Amount));
            Assert.Equal(line.Attributed.Subcontracting - line.StandardCredit.Subcontracting, Variance(line, VarianceType.Subcontracting));
        }
    }

    private static void AssertWithin(decimal expected, decimal actual, decimal tolerance) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"Expected {expected} within {tolerance}, got {actual}.");

    private static void RerunningTheWorkersChangesNothing(ManufacturingHarness h)
    {
        var journal = h.Kernel.Journal.Count;
        var values = h.Values();
        h.Redeliver();
        h.Redeliver(freshWorkers: true);
        Assert.Equal(journal, h.Kernel.Journal.Count);
        Assert.Equal(values, h.Values());
    }

    [Fact]
    public void Property_subcontract_histories_keep_GRNI_WIP_and_the_variances_exact()
    {
        var committed = new int[Kinds];

        var scripted = RunScript(Scripted, committed);
        CheckAfterTheClose(scripted);
        for (var kind = 0; kind < Kinds; kind++)
        {
            Assert.True(committed[kind] > 0, $"The scripted history must commit kind {(Kind)kind}: {string.Join(",", committed)}");
        }

        Steps.Sample(
            steps =>
            {
                var script = RunScript(steps, committed);
                CheckAfterTheClose(script);
                RerunningTheWorkersChangesNothing(script.H);
                ReplayAssert.RebuildsIdenticalState(script.H.Kernel);
            },
            iter: Iterations,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{(Kind)s.Item1}:{s.Item2}")));
    }

    [Fact]
    public void Property_the_values_do_not_depend_on_when_the_workers_run()
    {
        // "Independence of timing" with subcontract cost lines and invoice differences.
        var committed = new int[Kinds];
        Steps.Sample(
            steps =>
            {
                var running = RunScript(steps, committed, honourStops: false);
                var stopping = RunScript(steps, committed, honourStops: true);

                Assert.Equal(running.H.Values(), stopping.H.Values());
                Assert.Equal(
                    CostOf(running.H.Kernel, running.Docs.Mo6)!.Outputs.Select(o => (o.Lot, o.Attributed, o.Variances.Sum(v => v.Amount))).ToArray(),
                    CostOf(stopping.H.Kernel, stopping.Docs.Mo6)!.Outputs.Select(o => (o.Lot, o.Attributed, o.Variances.Sum(v => v.Amount))).ToArray());
            },
            iter: 8,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => $"{(Kind)s.Item1}:{s.Item2}")));
    }

    [Fact]
    public async Task Property_received_not_invoiced_lists_exactly_the_live_uninvoiced_subcontract_receipts()
    {
        // GRNI = receipts not invoiced, against the read (the read is async, so the histories are checked after the run).
        var committed = new int[Kinds];
        var histories = new List<Script>();
        Steps.Sample(steps => histories.Add(RunScript(steps, committed, finish: false)), iter: 4, threads: 1);
        histories.Add(RunScript(Scripted, committed, finish: false));

        foreach (var script in histories)
        {
            var rows = (await All<ReceivedNotInvoicedRow>(script.H.Kernel, OrderReadNames.ReceivedNotInvoiced))
                .Where(r => r.OrderNo == script.Docs.Po6).ToArray();
            Assert.Equal(script.NotInvoiced, rows.Sum(r => r.Value));
            Assert.Equal(-GrniV3(script.H.Kernel), rows.Sum(r => r.Value));
        }
    }
}
