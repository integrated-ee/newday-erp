using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>DD20–DD23 on <c>memory</c> (docs/specs/demo-data.md 2.6, 9.3): idempotent rerun, changed options, resume, failure.</summary>
[Collection(SmallRunGroup.Name)]
public sealed class ResumeTests(SmallRunFixture fixture)
{
    private RecordedRun Baseline => fixture.Run.AssertComplete();

    [Fact]
    public async Task DD20_running_again_sends_the_same_plans_every_one_a_duplicate_and_appends_nothing()
    {
        // [SCENARIO] DD20: the small run committed; the same command again.
        var first = (await Demo.RunAsync(Demo.SmallRun())).AssertComplete();
        var before = Counts.Of(first.Kernel);

        var again = (await Demo.RunAsync(Demo.SmallRun(), first.Target)).AssertComplete();

        Assert.Equal(before, Counts.Of(first.Kernel));
        Assert.Equal(first.Plans.Select(p => p.Plan.PlanId), again.Executions.Select(s => s.Plan.Plan.PlanId));
        Assert.All(again.Executions, s => Assert.True(s.Result.Duplicate, $"Plan {s.Plan.Key} was not a duplicate."));
        Assert.Equal(again.Report.PlansSent, again.Report.PlansDuplicate);
        Assert.Equal(0, again.Report.PlansCommitted);
        Assert.Equal(first.Report.PlansSent, again.Report.PlansSent);
        Assert.Equal(first.Report.Fingerprints, again.Report.Fingerprints);
    }

    [Theory]
    [InlineData("today")]
    [InlineData("seed")]
    public async Task DD21_the_same_company_name_with_other_options_is_refused_naming_the_option(string option)
    {
        // [SCENARIO] DD21: the manifest of the first plan is compared before anything is sent. Only the company plan is
        // needed, so the first run stops after it.
        var target = new MemoryTarget();
        var created = await Demo.RunAsync(Demo.SmallRun(), target, TodayTests.CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);
        Assert.NotEmpty(created.Committed);
        var before = Counts.Of(target.Kernel);
        var changed = option == "today" ? Demo.SmallRun(today: new DateOnly(2026, 11, 30)) : Demo.SmallRun(seed: 407);

        var run = await Demo.RunAsync(changed, target);

        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = run.Report.Error!;
        Assert.Equal("demo.options-changed", error.Code);
        var named = (error.Args ?? new Dictionary<string, string>()).Where(a => a.Key.StartsWith(option, StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(named);
        var values = string.Join(" ", named.Select(a => a.Value));
        var (old, @new) = option == "today" ? ("2026-12-04", "2026-11-30") : ("406", "407");
        Assert.Contains(old, values, StringComparison.Ordinal);
        Assert.Contains(@new, values, StringComparison.Ordinal);
        Assert.DoesNotContain(error.Args!.Keys, k => k.StartsWith(option == "today" ? "seed" : "today", StringComparison.Ordinal));
        Assert.Empty(run.Executions);
        Assert.Equal(before, Counts.Of(target.Kernel));
    }

    [Fact]
    public async Task DD21_a_company_of_that_name_created_by_hand_has_no_manifest_and_is_refused()
    {
        // [SCENARIO] DD21, last case: the company id is version 5 of the name, so a hand-made company with that id is found.
        var target = new MemoryTarget();
        var company = DemoIds.Company(Demo.CompanyName);
        var context = new CommandContext(target.Tenant, new CompanyId(company), DemoActors.Owner, Provenance: new Provenance("Set up by hand"));
        using (target.Clock.Set(Demo.Tallinn(new DateOnly(2026, 8, 3), 10)))
        {
            var made = await target.Kernel.ExecuteAsync(
                context,
                new NewDay.Modules.Finance.CreateCompany(Guid.NewGuid(), company, Demo.CompanyName, "19900001", "EUR", "EE", new DateOnly(2026, 1, 1)),
                Demo.Ct);
            Assert.True(made.Committed, Demo.Canonical(made.Errors));
        }

        var before = Counts.Of(target.Kernel);

        var run = await Demo.RunAsync(Demo.SmallRun(), target);

        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        Assert.Equal("demo.options-changed", run.Report.Error?.Code);
        var manifest = run.Report.Error!.Args!.Where(a => a.Key.StartsWith("manifest", StringComparison.Ordinal)).Select(a => a.Value).ToArray();
        Assert.Contains(manifest, v => v.Contains("none", StringComparison.Ordinal));
        Assert.Empty(run.Executions);
        Assert.Equal(before, Counts.Of(target.Kernel));
    }

    [Fact]
    public async Task DD22_a_cancelled_run_keeps_exactly_its_committed_plans_and_the_same_command_resumes_it()
    {
        // [SCENARIO] DD22: cancelled after 40 plans (one lane at a time, so exactly 40), then the same command again.
        var target = new MemoryTarget();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Demo.Ct);
        var committed = 0;
        DemoPlanInterceptor stopAfter40 = async (plan, mode, next, ct) =>
        {
            var result = await next(plan, mode, ct);
            if (mode == ExecutionMode.Execute && result.Committed && Interlocked.Increment(ref committed) == 40)
            {
                await cancel.CancelAsync();
            }

            return result;
        };

        var first = await Demo.RunAsync(Demo.SmallRun(parallel: 1), target, stopAfter40, cancellationToken: cancel.Token);

        Assert.Equal(DemoRunStatus.Cancelled, first.Report.Status);
        Assert.Equal(40, first.Committed.Count);
        Assert.Equal(40, first.Report.PlansCommitted);
        Assert.Equal(40, target.Kernel.Audit.Select(a => a.PlanId).Where(first.PlanIds.Contains).Distinct().Count());
        Assert.DoesNotContain(first.Executions.Skip(40), s => s.Result.Committed);
        foreach (var lane in first.Committed.GroupBy(s => s.Plan.Lane))
        {
            var reported = Assert.Single(first.Report.Lanes, l => l.Lane == lane.Key);
            Assert.Equal(lane.Last().Plan.Key, reported.LastCommittedPlan);
        }

        var second = (await Demo.RunAsync(Demo.SmallRun(parallel: 1), target)).AssertComplete();

        Assert.Equal(first.Committed.Select(s => s.Plan.Plan.PlanId), second.Executions.Take(40).Select(s => s.Plan.Plan.PlanId));
        Assert.All(second.Executions.Take(40), s => Assert.True(s.Result.Duplicate));
        Assert.All(second.Executions.Skip(40), s => Assert.False(s.Result.Duplicate, $"Plan {s.Plan.Key} came back as a duplicate."));
        Assert.Equal(40, second.Report.PlansDuplicate);
        Assert.Equal(Baseline.Report.Fingerprints, second.Report.Fingerprints);
    }

    [Fact]
    public async Task DD23_a_refused_plan_stops_the_run_writes_nothing_and_the_next_run_completes()
    {
        const int parallel = 4;
        // [SCENARIO] DD23: plan k (a people plan in mid-September) is refused on the first run only. The fault adds a step
        // the kernel refuses (reopening a period that does not exist), so the whole plan is refused atomically.
        var target = new MemoryTarget();
        DemoPlan? faulted = null;
        var lockObject = new Lock();
        DemoPlanInterceptor refuseK = (plan, mode, next, ct) =>
        {
            lock (lockObject)
            {
                if (faulted is null && mode == ExecutionMode.Execute && plan.Lane.StartsWith("people/", StringComparison.Ordinal) && plan.BusinessDate >= new DateOnly(2026, 9, 15))
                {
                    faulted = plan;
                }
            }

            if (ReferenceEquals(faulted, plan))
            {
                var broken = new CommandPlan(plan.Plan.PlanId, [.. plan.Plan.Commands, new ReopenPeriod(Guid.NewGuid(), new DateOnly(1999, 1, 1))]);
                return next(plan with { Plan = broken }, mode, ct);
            }

            return next(plan, mode, ct);
        };

        var first = await Demo.RunAsync(Demo.SmallRun(parallel: parallel), target, refuseK);

        Assert.NotNull(faulted);
        Assert.Equal(DemoRunStatus.Failed, first.Report.Status);
        var error = first.Report.Error!;
        Assert.Equal("demo.command-refused", error.Code);
        Assert.Equal(faulted.Lane, error.Args?["lane"]);
        Assert.Equal(faulted.Key, error.Args?["planKey"]);
        Assert.Contains("period.not-found", Demo.Canonical(error.Args), StringComparison.Ordinal);
        Assert.DoesNotContain(target.Kernel.Audit, a => a.PlanId == faulted.Plan.PlanId);

        // The other lanes stop at the barrier: nothing of a later stage or day is sent after the refusal.
        var refusedAt = first.Executions.Single(s => s.Plan.Plan.PlanId == faulted.Plan.PlanId).Index;
        Assert.All(
            first.Executions.Where(s => s.Index > refusedAt),
            s => Assert.True(
                s.Plan.BusinessDate == faulted.BusinessDate && s.Plan.Stage == faulted.Stage,
                $"Plan {s.Plan.Key} ({s.Plan.BusinessDate}, {s.Plan.Stage}) was sent after plan k was refused."));
        var second = (await Demo.RunAsync(Demo.SmallRun(parallel: parallel), target)).AssertComplete();

        Assert.Equal(Baseline.Report.Fingerprints, second.Report.Fingerprints);
        Assert.Contains(second.Committed, s => s.Plan.Plan.PlanId == faulted.Plan.PlanId && !s.Result.Duplicate);
    }
}
