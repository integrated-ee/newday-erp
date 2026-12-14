using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;
using static NewDay.Modules.Ledger.Tests.OpenItemsKit;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec month-end §6, "Invariants (property-tested)", in memory, over <see cref="OpenItemsHistory"/>:
/// <list type="bullet">
/// <item>the new reads give the old results to the cent: <c>revaluation.post</c>, its simulation and the close blocker
/// agree with the release-before algorithm reading every invoice and credit memo (<see cref="OpenItemsKit.Oracle"/>);</item>
/// <item>the rows are the open items and each month's activity after every command; simulations and refused plans change
/// no row; a retried command is a duplicate;</item>
/// <item>replay rebuilds the rows (states and versions);</item>
/// <item>what decision 25 calls unused never reruns the revaluation: <see cref="ReadSet.FindChanged"/> over its reads is
/// empty and a fresh decision is the same.</item>
/// </list>
/// </summary>
public sealed class RevaluationOpenItemsPropertyTests
{
    private static string Print((OpenItemsHistory.Setup Setup, OpenItemsHistory.Op[] Ops) history) => Json(new { history.Setup, history.Ops });

    private static string Describe(ExecutionResult result) =>
        Json(result.Steps.Select(s => new { s.Events, s.JournalEntries, s.Numbers, s.Errors }).ToArray());

    [Fact]
    public void The_new_reads_give_the_old_results_to_the_cent() =>
        OpenItemsHistory.Histories.Sample(
            history =>
            {
                var kernel = new OpenItemsHistory.Runner().Run(history.Setup, history.Ops).Kernel;
                foreach (var date in OpenItemsHistory.PeriodEnds)
                {
                    var oracle = Oracle(kernel, date);
                    var command = new PostRevaluation(Id(), date);

                    var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
                    AssertAgreesWithOracle(simulated, oracle, date, "simulated");

                    // The close blocker computes the same thing (decision 28): not posted when an item has a difference, one
                    // rate-missing per currency without a usable rate, in ordinal order; neither when nothing is due.
                    var close = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), MonthOf(date))));
                    var blockers = close.Errors.Where(e => e.Code is LedgerErrors.RevaluationNotPosted or LedgerErrors.RateMissing).ToArray();
                    Assert.Equal(oracle.Items.Count > 0, blockers.Any(e => e.Code == LedgerErrors.RevaluationNotPosted));
                    Assert.Equal(
                        oracle.Unusable.Select(u => u.Currency).ToArray(),
                        blockers.Where(e => e.Code == LedgerErrors.RateMissing).Select(e => e.Args?["currency"]).ToArray());

                    var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    Assert.Equal(Describe(simulated), Describe(executed));
                    AssertAgreesWithOracle(executed, oracle, date, "executed");
                }
            },
            iter: 40,
            threads: 1,
            print: Print);

    [Fact]
    public void After_every_command_the_rows_are_the_open_items_and_replay_rebuilds_them() =>
        OpenItemsHistory.Histories.Sample(
            history =>
            {
                var runner = new OpenItemsHistory.Runner(CheckedExecute).Run(history.Setup, history.Ops);
                var kernel = runner.Kernel;

                Assert.Equal(Json(ExpectedRowContent(kernel)), Json(ActualRowContent(kernel)));
                Assert.Equal(Json(RowSnapshot(kernel)), Json(RowSnapshot(kernel.Replay())));
                ReplayAssert.RebuildsIdenticalState(kernel);

                // A refused plan changes no row either: an unknown document refuses the second step after the first ran.
                var rows = Json(RowSnapshot(kernel));
                var refused = kernel.Execute(TestContexts.Default, CommandPlan.Of(SaleOf(10.00m, Nov(10)), Receive(1.00m, Nov(10), "SI-99999")));
                Assert.False(refused.Committed);
                Assert.Equal(rows, Json(RowSnapshot(kernel)));
            },
            iter: 20,
            threads: 1,
            print: Print);

    /// <summary>Simulates (no row changes), executes, checks the rows against decision 21, retries (a duplicate, no row changes).</summary>
    private static ExecutionResult CheckedExecute(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var before = Json(RowSnapshot(kernel));
        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
        Assert.Equal(before, Json(RowSnapshot(kernel)));

        var executed = kernel.Execute(context, CommandPlan.Of(command));
        if (!executed.Committed)
        {
            Assert.Equal(before, Json(RowSnapshot(kernel)));
            return executed;
        }

        Assert.Equal(Describe(simulated), Describe(executed));
        Assert.Equal(Json(ExpectedRowContent(kernel)), Json(ActualRowContent(kernel)));
        var after = Json(RowSnapshot(kernel));
        var retry = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(retry.Duplicate, $"A retry of {ContractNameAttribute.Of(command.GetType())} must be a duplicate.");
        Assert.Equal(after, Json(RowSnapshot(kernel)));
        return executed;
    }

    // --- decision 25: what the revaluation does not use does not rerun it ------------------------------------------------

    /// <summary>A change of a class decision 25 calls unused for a revaluation on 30 Nov.</summary>
    /// <param name="Kind">0 EUR sale, 1 EUR purchase, 2 EUR item paid, 3 payment not applied, 4 USD item posted after the date, 5 settlement of such an item, 6 a December part payment of an item posted by the date that stays open and already had a December event.</param>
    private sealed record Unused(int Kind, int Target, int Day, int Cents);

    private static readonly Gen<Unused> UnusedGen =
        Gen.Select(Gen.Int[0, 6], Gen.Int[0, 1_000], Gen.Int[0, 121], Gen.Int[100, 200_000], (k, t, d, c) => new Unused(k, t, d, c));

    /// <summary>The givens: §6 plus random USD and EUR items by 30 Nov, some part paid in November and some in December.</summary>
    private sealed record Base(int[] UsdCents, int[] EurCents, bool[] PaidInDecember);

    private static readonly Gen<Base> BaseGen =
        Gen.Select(Gen.Int[100, 300_000].Array[1, 8], Gen.Int[100, 300_000].Array[0, 4], Gen.Bool.Array[8], (u, e, p) => new Base(u, e, p));

    [Fact]
    public void What_decision_25_calls_unused_never_reruns_the_revaluation() =>
        Gen.Select(BaseGen, UnusedGen.Array[1, 25], (b, u) => (b, u)).Sample(
            sample =>
            {
                var (givens, changes) = sample;
                var kernel = Section6Kernel();
                var usd = new List<string> { "SI-1" };
                for (var i = 0; i < givens.UsdCents.Length; i++)
                {
                    var no = NumberOf(Run(kernel, SaleOf(givens.UsdCents[i] / 100m, Nov(1 + (i * 3)))), Sales.SalesNumberSeries.Invoice);
                    usd.Add(no);
                    if (givens.PaidInDecember[i])
                    {
                        _ = Run(kernel, Receive(0.01m, Dec(2), no)); // a December event; the item stays open
                    }
                }

                foreach (var cents in givens.EurCents)
                {
                    _ = Run(kernel, SaleOf(cents / 100m, Nov(7), currency: null));
                }

                var command = new PostRevaluation(Id(), Nov30);
                var decided = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
                Assert.True(decided.Succeeded, Json(decided.Errors));
                var reads = decided.Steps.SelectMany(s => s.Reads).ToArray();

                foreach (var change in changes)
                {
                    if (UnusedCommand(kernel, change, usd) is not { } unused)
                    {
                        continue;
                    }

                    var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(unused));
                    if (!result.Committed)
                    {
                        continue;
                    }

                    var changed = ReadSet.FindChanged(reads, kernel, kernel);
                    Assert.True(changed.Count == 0, $"{ContractNameAttribute.Of(unused.GetType())} {Json(unused)} changed reads the revaluation decided on: {string.Join(", ", changed.Select(c => c.ToString()))}");
                }

                var fresh = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
                Assert.Equal(Describe(decided), Describe(fresh));
            },
            iter: 40,
            threads: 1,
            print: sample => Json(new { sample.b, sample.u }));

    private static Command? UnusedCommand(InMemoryKernel kernel, Unused change, List<string> usdByTheDate)
    {
        var day = OpenItemsHistory.First.AddDays(change.Day);
        var december = Dec(1 + (change.Day % 31));
        var amount = change.Cents / 100m;
        var open = Items(kernel).Where(i => i.Item.Role == OpenItemRole.Invoice && i.ReversedOn is null && i.Remaining != 0m).OrderBy(i => i.Item.DocumentNo, StringComparer.Ordinal).ToArray();
        OpenItemState? Pick(Func<OpenItemState, bool> where)
        {
            var candidates = open.Where(where).ToArray();
            return candidates.Length == 0 ? null : candidates[change.Target % candidates.Length];
        }

        switch (change.Kind)
        {
            case 0:
                return SaleOf(amount, day, currency: null);
            case 1:
                return PurchaseInvoice(amount, null, day, "E-" + Guid.NewGuid().ToString("N")[..10]);
            case 2 when Pick(i => i.Item.Currency == Eur) is { } eur:
                var share = Math.Min(Math.Abs(eur.Remaining), amount);
                var on = eur.Item.PostingDate > day ? eur.Item.PostingDate : day;
                return eur.Item.Party == C ? Receive(share, on, eur.Item.DocumentNo, share, Eur) : Pay(share, on, eur.Item.DocumentNo, share, Eur);
            case 3:
                return change.Target % 2 == 0 ? Receive(amount, day, currency: change.Target % 4 == 0 ? Usd : Eur) : Pay(amount, day, currency: Usd);
            case 4:
                return change.Target % 2 == 0 ? SaleOf(amount, december) : PurchaseInvoice(amount, Usd, december, "U-" + Guid.NewGuid().ToString("N")[..10]);
            case 5 when Pick(i => i.Item.Currency == Usd && i.Item.PostingDate > Nov30) is { } after:
                var part = Math.Max(0.01m, decimal.Round(Math.Abs(after.Remaining) * (1 + (change.Target % 100)) / 100m, 2));
                var paidOn = after.Item.PostingDate > december ? after.Item.PostingDate : december;
                return after.Item.Party == C ? Receive(part, paidOn, after.Item.DocumentNo, part) : Pay(part, paidOn, after.Item.DocumentNo, part);
            case 6 when Pick(i => i.Item.Currency == Usd && i.Item.PostingDate <= Nov30 && i.Item.Party == C && Math.Abs(i.Remaining) > 0.01m
                                  && i.Settlements.Any(s => s.PostingDate.Month == 12 && s.PostingDate.Year == 2026)
                                  && usdByTheDate.Contains(i.Item.DocumentNo)) is { } stays:
                var less = Math.Min(Math.Abs(stays.Remaining) - 0.01m, Math.Max(0.01m, decimal.Round(amount / 10m, 2)));
                return Receive(less, december, stays.Item.DocumentNo, less);
            default:
                return null;
        }
    }
}
