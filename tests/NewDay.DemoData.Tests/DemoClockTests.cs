namespace NewDay.DemoData.Tests;

/// <summary>DD26 and the rules of the demo clock (docs/specs/demo-data.md 2.3).</summary>
public sealed class DemoClockTests
{
    private static readonly DateTimeOffset Nine = Demo.Tallinn(new DateOnly(2026, 9, 1), 9);

    [Fact]
    public void DD26_a_read_with_no_value_set_throws_instead_of_returning_wall_clock_time()
    {
        // [SCENARIO] DD26: a kernel read of the clock outside any plan throws; no wall-clock time is returned.
        var clock = new DemoClock();

        Assert.Throws<InvalidOperationException>(() => clock.GetUtcNow());
        Assert.Throws<InvalidOperationException>(() => clock.GetLocalNow());
    }

    [Fact]
    public void The_set_instant_is_returned_until_its_scope_ends()
    {
        var clock = new DemoClock();

        using (clock.Set(Nine))
        {
            Assert.Equal(Nine, clock.GetUtcNow());
            Assert.Equal(TimeSpan.Zero, clock.GetUtcNow().Offset);
        }

        Assert.Throws<InvalidOperationException>(() => clock.GetUtcNow());
    }

    [Fact]
    public void A_nested_scope_restores_the_outer_instant()
    {
        var clock = new DemoClock();
        var later = Nine.AddHours(2);

        using (clock.Set(Nine))
        {
            using (clock.Set(later))
            {
                Assert.Equal(later, clock.GetUtcNow());
            }

            Assert.Equal(Nine, clock.GetUtcNow());
        }
    }

    [Fact]
    public async Task The_instant_belongs_to_the_async_flow_that_set_it()
    {
        // Parallel lanes run in their own flows: one lane's instant is never another's, and a flow without one throws.
        var clock = new DemoClock();
        using var bothSet = new Barrier(2);
        var a = Task.Run(
            () =>
            {
                using var scope = clock.Set(Nine);
                bothSet.SignalAndWait(TestContext.Current.CancellationToken);
                return clock.GetUtcNow();
            },
            Demo.Ct);
        var b = Task.Run(
            () =>
            {
                using var scope = clock.Set(Nine.AddHours(6));
                bothSet.SignalAndWait(TestContext.Current.CancellationToken);
                return clock.GetUtcNow();
            },
            Demo.Ct);
        var unset = Task.Run(() => Record.Exception(() => clock.GetUtcNow()), Demo.Ct);

        Assert.Equal(Nine, await a);
        Assert.Equal(Nine.AddHours(6), await b);
        Assert.IsType<InvalidOperationException>(await unset);
    }
}

/// <summary>The demo clock in the small run: one instant per parallel stage, serial stages a minute apart (2.3).</summary>
[Collection(SmallRunGroup.Name)]
public sealed class DemoClockRunTests(SmallRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    [Fact]
    public void Every_plan_commits_at_its_stage_s_instant_on_its_business_day()
    {
        // People 09:00, approvals 09:30, CRM, sales and purchases 11:00, bank 15:00 (Europe/Tallinn); the close stage from
        // 17:00 a minute per plan; setup from 08:00 on the day before Start a minute per plan.
        var setupIndex = 0;
        var closeIndex = new Dictionary<DateOnly, int>();
        var firstCommit = Run.Kernel.Audit.GroupBy(a => a.PlanId).ToDictionary(g => g.Key, g => g.Select(a => a.CommittedAt).Distinct().ToArray());
        foreach (var plan in Run.Plans)
        {
            var expected = plan.Stage switch
            {
                DemoStage.Setup => Demo.Tallinn(Run.Report.Start.AddDays(-1), 8).AddMinutes(setupIndex++),
                DemoStage.People => Demo.Tallinn(plan.BusinessDate, 9),
                DemoStage.Approvals => Demo.Tallinn(plan.BusinessDate, 9, 30),
                DemoStage.Business => Demo.Tallinn(plan.BusinessDate, 11),
                DemoStage.Bank => Demo.Tallinn(plan.BusinessDate, 15),
                _ => Demo.Tallinn(plan.BusinessDate, 17).AddMinutes(Next(closeIndex, plan.BusinessDate)),
            };

            var committedAt = Assert.Single(firstCommit[plan.Plan.PlanId]);
            Assert.True(expected == committedAt, $"Plan {plan.Key} ({plan.Stage}) committed at {committedAt:O}, expected {expected:O}.");
        }
    }

    [Fact]
    public void Commit_times_never_decrease_along_commit_order()
    {
        // Known-as-of reads assume committed_at does not decrease along the kernel's commit order.
        var audit = Run.Kernel.Audit;
        for (var i = 1; i < audit.Count; i++)
        {
            Assert.True(audit[i].CommittedAt >= audit[i - 1].CommittedAt, $"Audit {i} ({audit[i].CommandName}) committed before audit {i - 1}.");
        }
    }

    [Fact]
    public void Every_plan_s_business_date_is_a_day_of_the_run_and_setup_comes_first()
    {
        var plans = Run.Plans;
        var setup = plans.TakeWhile(p => p.Stage == DemoStage.Setup).Count();

        Assert.True(setup > 0);
        Assert.DoesNotContain(plans.Skip(setup), p => p.Stage == DemoStage.Setup);
        Assert.All(plans.Skip(setup), p => Assert.InRange(p.BusinessDate, Demo.Start, Demo.Today));
    }

    private static int Next(Dictionary<DateOnly, int> counters, DateOnly day)
    {
        var n = counters.GetValueOrDefault(day);
        counters[day] = n + 1;
        return n;
    }
}
