using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;
using static NewDay.Modules.Ledger.Tests.OpenItemsKit;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// docs/specs/slice-4/period-close.md §8 (#318) as its erratum after #301 (items 1 and 2) leaves it: the behaviour that
/// holds whatever rows the revaluation finds its candidates through. PC84: RV-1 lists PI-1 and SI-1 only, SI-2's open item
/// (settled before November) is not read, no <c>ledger.currency-items</c> row is read, and the close commits; it no longer
/// says that no EUR row is read (every open row is read, and it holds EUR entries too). PC85: an item settled after E is
/// still revalued at its remaining amount as of E, also after the settlement is unapplied. Decision 20's rows are
/// withdrawn; the row assertions of PC84 and PC85 are #301's scenarios (month-end §6): G59 (the rows, an unapplication
/// putting an item back in its open row), G57 first case, G62 and G63 (what is not read), G33 and G57 second case (an
/// item settled after E is still revalued). PC86 and PC87 are #301's scenarios and property; PC88 is #301's row types
/// (the architecture tests' personal-data inventory); PC96 is withdrawn (G56).
/// Givens: §2's (month-end §4): SI-1 to C 124.00 USD and PI-1 from V 1000.00 USD posted 5 Nov at 0.92; USD 0.92 from 1 Oct
/// and 0.95 from 30 Nov; EUR is the base currency.
/// </summary>
public sealed class RevaluationCandidateTests
{
    private static RevaluedItem Pi1At095() => new("PI-1", V, Payables, Usd, -1000.00m, -920.00m, 0.95m, -950.00m, -30.00m);

    private static RevaluedItem Si1At095() => new("SI-1", C, Receivables, Usd, 124.00m, 114.08m, 0.95m, 117.80m, 3.72m);

    private static readonly RevaluationPosted Rv1 = new("RV-1", Nov30, Dec1, [Pi1At095(), Si1At095()], 3.72m, 30.00m);

    /// <summary>Simulates, then executes; both must give the same events and errors.</summary>
    private static ExecutionResult SimulateThenExecute(InMemoryKernel kernel, Command command)
    {
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command with { CommandId = Id() }));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(Json(new { simulated.Events, simulated.Errors }), Json(new { executed.Events, executed.Errors }));
        return executed;
    }

    [Fact]
    public void PC84_the_revaluation_reads_only_the_items_open_at_the_end_and_the_close_commits()
    {
        // [SCENARIO] PC84: also SI-2 (50.00 USD) posted 5 Oct and paid in full on 20 Oct, and SI-3 (80.00 EUR) posted 5 Nov.
        // RV-1 lists PI-1 and SI-1 only, as today; its recorded reads hold the open items of SI-1 and PI-1 and not SI-2's,
        // and no ledger.currency-items row. Then period.close November commits.
        var kernel = Section6Kernel();
        Assert.Equal("SI-2", NumberOf(Run(kernel, SaleOf(50.00m, Oct(5))), "SI"));
        _ = Run(kernel, Receive(50.00m, Oct(20), "SI-2"));
        Assert.Equal("SI-3", NumberOf(Run(kernel, SaleOf(80.00m, Nov(5), currency: Eur)), "SI"));
        Assert.Equal(0m, kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "SI-2"))!.Remaining);

        var revaluation = SimulateThenExecute(kernel, new PostRevaluation(Id(), Nov30));

        Assert.True(revaluation.Committed && revaluation.Succeeded, Json(revaluation.Errors));
        Assert.Equal(Json(Rv1), Json(Assert.Single(revaluation.Events.Select(e => e.Event).OfType<RevaluationPosted>())));
        var reads = ReadStreams(revaluation);
        Assert.Contains(PaymentStreams.OpenItem(Company, "SI-1").ToString(), reads);
        Assert.Contains(PaymentStreams.OpenItem(Company, "PI-1").ToString(), reads);
        Assert.DoesNotContain(PaymentStreams.OpenItem(Company, "SI-2").ToString(), reads);
        Assert.DoesNotContain(reads, r => r.StartsWith("ledger.currency-items/", StringComparison.Ordinal));

        var close = SimulateThenExecute(kernel, new ClosePeriod(Id(), Nov(1)));
        Assert.True(close.Committed && close.Succeeded, $"The close commits: {Json(close.Errors)}");
        Assert.Equal(Nov(1), Assert.Single(close.Events.Select(e => e.Event).OfType<PeriodClosed>()).Start);
    }

    [Fact]
    public void PC85_an_item_settled_after_the_end_is_revalued_at_its_remaining_amount_as_of_the_end()
    {
        // [SCENARIO] PC85: SI-1 paid in full by a payment dated 10 Dec (December open). revaluation.post 30 Nov lists SI-1
        // (remaining 124.00 as of 30 Nov) and PI-1, as the full scan. After the settlement is unapplied on 12 Dec, the
        // revaluation still lists SI-1 at 124.00.
        var kernel = Section6Kernel();
        var payment = Receive(124.00m, Dec(10), "SI-1");
        _ = Run(kernel, payment);
        Assert.Equal(0m, kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "SI-1"))!.Remaining);

        var settled = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new PostRevaluation(Id(), Nov30)));
        Assert.True(settled.Succeeded, Json(settled.Errors));
        Assert.Equal(Json(Rv1), Json(Assert.Single(settled.Events.Select(e => e.Event).OfType<RevaluationPosted>())));
        Assert.Contains(PaymentStreams.OpenItem(Company, "SI-1").ToString(), ReadStreams(settled));

        _ = Run(kernel, new UnapplySettlement(Id(), payment.CommandId, Dec(12)));
        Assert.Equal(124.00m, kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "SI-1"))!.Remaining);

        var reopened = SimulateThenExecute(kernel, new PostRevaluation(Id(), Nov30));
        Assert.True(reopened.Committed && reopened.Succeeded, Json(reopened.Errors));
        Assert.Equal(Json(Rv1), Json(Assert.Single(reopened.Events.Select(e => e.Event).OfType<RevaluationPosted>())));
    }
}
