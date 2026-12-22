using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Manufacturing.Tests.Perf515;
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// #786: <see cref="ProductionCostingWorker.BeginPass"/> lets a host that hands on a batch of committed events have the
/// fixed overhead rules' expense accounts read once per company and pass. A rule set after that read counts from the next
/// pass; outside a pass nothing is remembered; the period events always read; and the settlements are those of a worker
/// without passes. OH-CNC is fixed with N 100 h and expense account 4300; its new versions add 4200 (Payroll).
/// </summary>
public sealed class OverheadPassScopeTests
{
    private static PostJournal Journal(DateOnly date, string account, decimal amount) =>
        new(Id(), date, "Journal", [new JournalLineInput(account, amount), new JournalLineInput(RetainedEarnings, -amount)]);

    /// <summary>An OH-CNC version whose expense accounts are 4300 and, when <paramref name="payroll"/>, 4200.</summary>
    private static SetOverheadRule Rule(DateOnly from, bool payroll) =>
        new SetOverheadRule(Id(), OhCnc, from, OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc)
            .AsFixed(100m, payroll ? [Depreciation, Payroll] : [Depreciation]);

    /// <summary>November and December with 12 CNC hours and 2,000.00 of depreciation each, settled; the workers stopped.</summary>
    private static (ManufacturingHarness H, CountedWorker Probe) Settled()
    {
        CountedWorker? probe = null;
        var h = new ManufacturingHarness(ClockedKernel(Givens()), Company, k => (probe = new CountedWorker(k)).Worker);
        foreach (var command in (Command[])[.. GStockM2(), Rule(Oct(1), payroll: false), .. KWithCnc()])
        {
            h.Run(command);
        }

        foreach (var first in new[] { Nov1, Dec1 })
        {
            KOrder(h, 2m, first.AddDays(1), 12m);
            h.Run(Expense(first.AddDays(14), 2000.00m));
            h.Run(new SettleFixedOverhead(Id(), OhCnc, first, 2000.00m));
        }

        h.Stop();
        return (h, probe!);
    }

    private static (DateOnly Period, decimal Actual, decimal Absorbed)[] Settlements(ManufacturingHarness h) =>
        [.. h.Kernel.Log.Select(e => e.Event).OfType<FixedOverheadSettled>().Skip(2).Select(s => (s.Period, s.ActualFixedOverhead, s.Absorbed))];

    /// <summary>Commits <paramref name="command"/> and hands its events to the production worker.</summary>
    private static async Task HandOnAsync(ManufacturingHarness h, Command command)
    {
        h.Run(command);
        foreach (var recorded in h.Kernel.Log.Where(e => e.CommandId == command.CommandId).ToArray())
        {
            await h.Production.HandleAsync(recorded, Ct);
        }
    }

    [Fact]
    public async Task A_rule_set_inside_a_pass_counts_from_the_next_pass_which_reads_the_whole_actual_overhead()
    {
        // [SCENARIO] BeginPass: "A rule set after the read is first seen after the pass, as if this pass's commands ... had been
        // handled just before it was set; settling a month later reads the whole actual overhead, their postings included".
        var (h, _) = Settled();
        using (h.Production.BeginPass())
        {
            await HandOnAsync(h, Journal(Nov(16), Payroll, 10.00m)); // The pass reads the accounts: 4300 only.
            await HandOnAsync(h, Rule(Nov(15), payroll: true));
            await HandOnAsync(h, Journal(Nov(20), Payroll, -1900.00m));
            Assert.Empty(Settlements(h));
        }

        using (h.Production.BeginPass())
        {
            await HandOnAsync(h, Journal(Nov(21), Payroll, 90.00m));
        }

        // F = 2,000 + 10 - 1,900 + 90 = 200.00; A = min(240, 200 x 12 / 100) = 24.00.
        Assert.Equal([(Nov1, 200.00m, 24.00m)], Settlements(h));
    }

    [Fact]
    public async Task A_rule_set_after_the_pass_ended_counts_at_once()
    {
        // [SCENARIO] "outside a pass they are read for every command and nothing is remembered": the pass is over, no new one
        // is begun; a rule is set and the next command already posts to its new account. And the other way round: 4200 taken
        // off again counts at once too.
        var (h, _) = Settled();
        var pass = h.Production.BeginPass();
        await HandOnAsync(h, Journal(Nov(16), Payroll, 10.00m));
        pass.Dispose();
        pass.Dispose();

        await HandOnAsync(h, Rule(Nov(15), payroll: true));
        await HandOnAsync(h, Journal(Nov(20), Payroll, -1910.00m));
        Assert.Equal([(Nov1, 100.00m, 12.00m)], Settlements(h));

        await HandOnAsync(h, Rule(Nov(16), payroll: false));
        await HandOnAsync(h, Journal(Nov(21), Payroll, 500.00m));
        Assert.Single(Settlements(h));
    }

    [Fact]
    public async Task A_later_pass_takes_the_place_of_the_one_before_and_reads_the_rules_anew()
    {
        // [SCENARIO] "A second pass started before the first is disposed takes its place".
        var (h, _) = Settled();
        using var first = h.Production.BeginPass();
        await HandOnAsync(h, Journal(Nov(16), Payroll, 10.00m));
        await HandOnAsync(h, Rule(Nov(15), payroll: true));

        using var second = h.Production.BeginPass();
        await HandOnAsync(h, Journal(Nov(20), Payroll, -1910.00m));

        Assert.Equal([(Nov1, 100.00m, 12.00m)], Settlements(h));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Disposing_a_pass_after_a_later_one_started_does_not_end_the_later_one(bool disposeFirst)
    {
        // [SCENARIO] "disposing it again, or after a later pass started, does nothing": the second pass read 4300 only; the
        // rule then set is not seen in it, whether or not the first pass is disposed meanwhile, and is seen once it ends.
        var (h, _) = Settled();
        var first = h.Production.BeginPass();
        await HandOnAsync(h, Journal(Nov(16), Payroll, 10.00m));
        var second = h.Production.BeginPass();
        await HandOnAsync(h, Journal(Nov(17), Payroll, 10.00m));
        await HandOnAsync(h, Rule(Nov(15), payroll: true));
        if (disposeFirst)
        {
            first.Dispose();
        }

        await HandOnAsync(h, Journal(Nov(20), Payroll, -1930.00m));
        Assert.Empty(Settlements(h));

        second.Dispose();
        await HandOnAsync(h, Journal(Nov(21), Payroll, 10.00m));
        Assert.Equal([(Nov1, 100.00m, 12.00m)], Settlements(h));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_rule_that_takes_an_account_away_settles_nothing_until_a_posting_to_an_account_it_still_names(bool passes)
    {
        // [SCENARIO] Ruling on #786: a rule version that removes an expense account does not settle the month again, with or
        // without a pass, nor does a posting to the removed account; one to a still-named account does, on the whole actual
        // overhead of the accounts now named. November has 2,000.00 on 4300 (the givens).
        var (h, _) = Settled();
        await HandOnAsync(h, Rule(Nov(15), payroll: true));
        using (passes ? h.Production.BeginPass() : null)
        {
            await HandOnAsync(h, Journal(Nov(20), Payroll, -1900.00m)); // The pass reads 4300 and 4200.
            Assert.Equal([(Nov1, 100.00m, 12.00m)], Settlements(h));

            await HandOnAsync(h, Rule(Nov(16), payroll: false));
            await HandOnAsync(h, Journal(Nov(21), Payroll, 1.00m));
            Assert.Single(Settlements(h));
        }

        using (passes ? h.Production.BeginPass() : null)
        {
            await HandOnAsync(h, Journal(Nov(21), Payroll, 1.00m));
            Assert.Single(Settlements(h));

            await HandOnAsync(h, Journal(Nov(22), Depreciation, 10.00m));
        }

        // F = 2,000 + 10 on 4300 alone; A = min(20 x 12, 2,010 x 12 / 100) = 240.00.
        Assert.Equal([(Nov1, 100.00m, 12.00m), (Nov1, 2010.00m, 240.00m)], Settlements(h));
    }

    [Fact]
    public async Task A_period_event_inside_a_pass_reads_the_rules_anew()
    {
        // [SCENARIO] Modules.Manufacturing.md "and always for the three period events": inside the pass that does not see the
        // rule, reopening November checks its settled month under the rule as it is.
        var (h, _) = Settled();
        using var pass = h.Production.BeginPass();
        await HandOnAsync(h, Journal(Nov(16), Payroll, 10.00m));
        await HandOnAsync(h, Rule(Nov(15), payroll: true));
        await HandOnAsync(h, Journal(Nov(20), Payroll, -1910.00m));
        Assert.Empty(Settlements(h));

        h.Run(new SoftClosePeriod(Id(), Nov1, []));
        await HandOnAsync(h, new ReopenPeriod(Id(), Nov1));

        Assert.Contains((Nov1, 100.00m, 12.00m), Settlements(h));
    }

    [Fact]
    public async Task A_pass_reads_less_than_the_same_commands_without_one_and_settles_the_same()
    {
        // [SCENARIO] "once per company instead of once per command handled": ten unrelated journals and one posting to 4300.
        var states = new List<int>();
        var results = new List<string>();
        foreach (var passes in new[] { true, false })
        {
            var (h, probe) = Settled();
            var pass = passes ? h.Production.BeginPass() : null;
            probe.Reset();
            for (var i = 0; i < 10; i++)
            {
                await HandOnAsync(h, Journal(Nov(20), Payroll, 1.00m));
            }

            states.Add(probe.Snapshot().StatesRead);
            await HandOnAsync(h, Journal(Dec(20), Depreciation, -1900.00m));
            pass?.Dispose();
            results.Add(Json(Settlements(h)) + h.Values());
            Assert.Equal([(Dec1, 100.00m, 12.00m)], Settlements(h));
        }

        Assert.True(states[0] * 2 <= states[1], $"Ten commands in one pass read {states[0]} states, without a pass {states[1]}.");
        Assert.Equal(results[1], results[0]);
    }

    // --- the property ------------------------------------------------------------------------------------------------------

    private static readonly Gen<int[][][]> Rounds = Gen.Int[0, 999].Array[4].Array[0, 4].Array[1, 6];

    [Fact]
    public void Property_passes_settle_what_a_new_worker_for_every_command_settles()
    {
        // [SCENARIO] #786 "no result may differ": rounds of committed journals on 4300 and 4200 in both settled months, handed
        // on after each round, with the rule changed between some rounds. One worker with a pass per round against a new
        // worker without passes for every command: the same settlements in the same order, and the same ledger.
        Rounds.Sample(
            rounds => ComparePassesAsync(rounds).GetAwaiter().GetResult(),
            iter: 25,
            threads: 1,
            print: rounds => Json(rounds));
    }

    private static async Task ComparePassesAsync(int[][][] rounds)
    {
        var results = new List<string>();
        foreach (var passes in new[] { true, false })
        {
            var (h, _) = Settled();
            for (var r = 0; r < rounds.Length; r++)
            {
                if (rounds[r].Length > 0 && rounds[r][0][3] % 2 == 0)
                {
                    h.Run(Rule(Nov(10 + r), payroll: rounds[r][0][3] % 4 == 0));
                }

                var mark = h.Kernel.Log.Count;
                foreach (var op in rounds[r])
                {
                    var date = op[0] % 2 == 0 ? Nov(16 + (op[2] % 10)) : Dec(16 + (op[2] % 10));
                    h.Run(Journal(date, op[1] % 2 == 0 ? Depreciation : Payroll, op[2] % 3 == 0 ? 300.00m : -((op[2] % 7) + 1) * 100.00m));
                }

                var pass = passes ? h.Production.BeginPass() : null;
                foreach (var recorded in h.Kernel.Log.Skip(mark).ToArray())
                {
                    var worker = passes ? h.Production : new ProductionCostingWorker(h.Kernel, h.Kernel, TestContexts.Default.Tenant) { Explain = h.Kernel.Explainer() };
                    await worker.HandleAsync(recorded, Ct);
                }

                pass?.Dispose();
            }

            results.Add(Json(Settlements(h)) + h.Values());
        }

        Assert.Equal(results[1], results[0]);
    }
}
