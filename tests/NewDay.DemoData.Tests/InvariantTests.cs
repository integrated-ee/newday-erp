using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Projects;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD30–DD38 and DD79 on the small run on <c>memory</c> (docs/specs/demo-data.md 7, 9.4), and the invariants of CLAUDE.md
/// the run touches. Each test asserts <c>verify</c>'s check and, where the kernel lets a test see it, the invariant
/// itself from the kernel's own log, journal and audit trail.
/// </summary>
[Collection(SmallRunGroup.Name)]
public sealed class InvariantTests(SmallRunFixture fixture)
{
    private static readonly DateOnly September = new(2026, 9, 1);
    private static readonly DateOnly October = new(2026, 10, 1);

    private RecordedRun Run => fixture.Run.AssertComplete();

    private void Passed(string id)
    {
        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == id);
        Assert.True(check.Passed, $"{id}: {string.Join("; ", check.Findings)}");
        Assert.Empty(check.Findings);
    }

    [Fact]
    public void Verify_runs_after_generate_with_every_check_of_section_7_and_they_all_pass()
    {
        var ids = new[] { "V1", "V2", "V3", "V4", "V5", "V6", "V7", "V8", "V9", "V10", "key-figures", "smoke" };
        Assert.Equal(ids.Order(StringComparer.Ordinal), fixture.Verify.Checks.Select(c => c.Id).Order(StringComparer.Ordinal));
        Assert.True(fixture.Verify.Passed);
        Assert.NotNull(Run.Report.Verification);
        Assert.Equal(Demo.Canonical(fixture.Verify), Demo.Canonical(Run.Report.Verification));
    }

    [Fact]
    public void DD30_V1_every_entry_balances_and_the_trial_balance_is_zero_for_every_month()
    {
        Passed("V1");
        LedgerAssert.Balanced(Run.Kernel);
        AuditAssert.EveryEntryAudited(Run.Kernel);
        foreach (var month in Run.Kernel.Journal.GroupBy(p => Demo.MonthStart(p.Entry.PostingDate)))
        {
            Assert.Equal(0m, month.SelectMany(p => p.Entry.Lines).Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
        }

        Assert.NotEmpty(Run.Kernel.Journal);
    }

    [Fact]
    public void DD31_V2_aged_receivables_match_the_open_items_and_the_control_accounts() => Passed("V2");

    [Fact]
    public void DD32_V3_aged_payables_match_the_open_purchase_invoices_and_the_control_accounts() => Passed("V3");

    [Fact]
    public void DD33_V4_KMD_and_VD_are_filed_for_September_and_October_only_and_R_s_amendment_covers_the_late_invoice()
    {
        Passed("V4");
        SmallScale.VatReturns(Run);

        // Filed on the 20th of the next month: Tue 20 Oct and Fri 20 Nov.
        var filedOn = Run.Audit.Where(a => a.CommandName == "vat.file-return")
            .Select(a => (Period: Demo.Json(a.Command).Date("periodStart"), Day: Demo.TallinnDate(a.CommittedAt)))
            .Distinct()
            .ToArray();
        Assert.Equal([(September, new DateOnly(2026, 10, 20)), (October, new DateOnly(2026, 11, 20))], filedOn.Order().ToArray());

        var late = Assert.Single(LateInvoices());
        var amendment = Assert.Single(Run.Events("vat.return-amended"));
        Assert.Contains(amendment.Arr("coveredLateDocuments"), d => d.Str("no") == late.Str("no"));
    }

    [Fact]
    public void DD33_V4_VD_is_filed_for_exactly_the_months_with_EU_sales() => VdMonths.AssertFiledForExactlyTheMonthsWithEuSales(Run);

    [Fact]
    public void DD34_V5_replay_rebuilds_identical_state()
    {
        Passed("V5");
        ReplayAssert.RebuildsIdenticalState(Run.Kernel);
    }

    [Fact]
    public void DD35_V6_the_bank_ties_out_and_the_open_lines_are_exactly_the_report_s_Recent_and_Unidentified()
    {
        Passed("V6");

        var statements = Run.Events("bank.statement-imported").OrderBy(e => e.Date("toDate")).ToArray();
        for (var i = 1; i < statements.Length; i++)
        {
            Assert.Equal(statements[i - 1].Dec("closingBalance"), statements[i].Dec("openingBalance"));
        }

        var imported = Run.Events("bank.entry-imported").ToDictionary(e => e.Id("entryId"));
        var cleared = new HashSet<Guid>();
        foreach (var e in Run.Kernel.Log)
        {
            switch (e.ContractName)
            {
                case "bank.entry-matched" or "bank.entry-posted-to-account":
                    cleared.Add(Demo.Json(e.Event).Id("entryId"));
                    break;
                case "bank.entry-unmatched" or "bank.entry-posting-reversed":
                    cleared.Remove(Demo.Json(e.Event).Id("entryId"));
                    break;
                default:
                    break;
            }
        }

        var open = imported.Keys.Where(id => !cleared.Contains(id)).ToHashSet();
        Assert.Equal(open.Order(), Run.Report.RecentBankEntries.Concat(Run.Report.UnidentifiedBankEntries).Order());
        Assert.NotEmpty(Run.Report.RecentBankEntries);

        // Recent: the lines of the last two imported statement days.
        var lastTwo = statements.TakeLast(2).Select(s => s.Str("statementId")).ToHashSet();
        Assert.All(Run.Report.RecentBankEntries, id => Assert.Contains(imported[id].Str("statementId"), lastTwo));

        // The bank G/L balance = the last statement's closing balance less the lines still open.
        var bankAccount = Assert.Single(Run.CommandsNamed("bank-account.create")).Str("glAccount");
        var gl = Run.Kernel.Journal.SelectMany(p => p.Entry.Lines).Where(l => l.Account == bankAccount && l.Ledger is null).Sum(l => l.Amount.Amount);
        Assert.Equal(statements[^1].Dec("closingBalance") - open.Sum(id => imported[id].Dec("amount")), gl);
    }

    [Fact]
    public void DD36_V7_periods_closed_as_section_2_4_and_September_reopened_once_on_26_October()
    {
        Passed("V7");
        SmallScale.ClosedMonths(Run);

        var periodEvents = Run.Kernel.Log.Where(e => e.ContractName is "period.closed" or "period.reopened")
            .Select(e => (e.ContractName, Start: Demo.Json(e.Event).Date("start"), e.CommandId))
            .ToArray();
        var reopen = Assert.Single(periodEvents, e => e.ContractName == "period.reopened");
        Assert.Equal(September, reopen.Start);
        var septemberCloses = periodEvents.Where(e => e.ContractName == "period.closed" && e.Start == September).ToArray();
        Assert.Equal(2, septemberCloses.Length);
        foreach (var month in Enumerable.Range(1, 10).Select(m => new DateOnly(2026, m, 1)).Where(m => m != September))
        {
            Assert.Single(periodEvents, e => e.ContractName == "period.closed" && e.Start == month);
        }

        var order = Run.CommitOrder;
        var audit = Run.Kernel.Audit;
        var firstClose = order[septemberCloses[0].CommandId];
        var reopened = order[reopen.CommandId];
        var closedAgain = order[septemberCloses[1].CommandId];
        Assert.True(firstClose < reopened && reopened < closedAgain);
        Assert.Equal(new DateOnly(2026, 10, 26), Demo.TallinnDate(audit[reopened].CommittedAt));
        Assert.Equal(new DateOnly(2026, 10, 26), Demo.TallinnDate(audit[closedAgain].CommittedAt));
        Assert.Contains("Late subcontractor invoice and a payroll error found", audit[reopened].Provenance.Reason, StringComparison.Ordinal);

        // Every entry dated in September that committed after its first close committed between the reopen and the close.
        var late = Run.Kernel.Journal.Where(p => Demo.MonthStart(p.Entry.PostingDate) == September && order[p.CommandId] > firstClose).ToArray();
        Assert.NotEmpty(late);
        Assert.All(late, p => Assert.InRange(order[p.CommandId], reopened + 1, closedAgain - 1));

        // The late subcontractor invoice, the payroll reversal and the corrected payroll are among them, dated in September.
        var lateInvoice = Assert.Single(LateInvoices());
        Assert.Equal(new DateOnly(2026, 9, 30), lateInvoice.Date("postingDate"));
        var reversal = Assert.Single(Run.EventsWithLog("ledger.journal-reversed"));
        Assert.InRange(order[reversal.Recorded.CommandId], reopened + 1, closedAgain - 1);
        Assert.Equal(September, Demo.MonthStart(reversal.Json.Date("postingDate")));
        var corrected = Run.EventsWithLog("ledger.journal-posted")
            .Where(e => e.Json.StrOrNull("description")?.StartsWith("Payroll", StringComparison.Ordinal) == true && order[e.Recorded.CommandId] > reopened && order[e.Recorded.CommandId] < closedAgain)
            .ToArray();
        Assert.Equal(September, Demo.MonthStart(Assert.Single(corrected).Json.Date("postingDate")));

        // The extra social tax goes with the next tax payment on Tue 10 Nov: the three taxes and one more line.
        var taxDay = Run.Events("bank.entry-imported").Where(e => e.Date("bookingDate") == new DateOnly(2026, 11, 10) && e.Dec("amount") < 0).ToArray();
        Assert.True(taxDay.Length >= 4, $"Only {taxDay.Length} outgoing bank lines on 10 Nov 2026.");
    }

    [Fact]
    public async Task DD37_V8_WIP_is_fully_posted_at_every_closed_month_end_and_posted_right_before_each_close()
    {
        Passed("V8");
        var order = Run.CommitOrder;
        var audit = Run.Kernel.Audit;
        var time = Run.Events("project-entry.time-recorded");

        foreach (var close in Run.Audit.Where(a => a.CommandName == "period.close" && Demo.Json(a.Command).Date("start") >= September))
        {
            var month = Demo.Json(close.Command).Date("start");
            var monthEnd = month.AddMonths(1).AddDays(-1);
            var closeDay = Demo.TallinnDate(close.CommittedAt);
            var active = time.Where(e => Demo.MonthStart(e.Date("date")) == month && e.Str("projectCode") != "INTERNAL").Select(e => e.Str("projectCode")).ToHashSet();
            var postedBefore = Run.Audit
                .Where(a => a.CommandName == "project.post-wip" && Demo.TallinnDate(a.CommittedAt) == closeDay && order[a.CommandId] < order[close.CommandId])
                .Select(a => Demo.Json(a.Command))
                .Where(c => c.Date("asOf") == monthEnd)
                .Select(c => c.Str("projectCode"))
                .ToHashSet();
            Assert.NotEmpty(active);
            Assert.True(active.IsSubsetOf(postedBefore), $"The close of {month:yyyy-MM} on {closeDay} had no WIP for {string.Join(", ", active.Except(postedBefore))}.");
        }

        // No period.close was refused: every one the engine sent committed.
        Assert.All(Run.Executions.Where(s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "period.close")), s => Assert.True(s.Result.Committed));

        // Simulating post-wip as of 31 Oct for every project active in October gives no entry. (As of 30 Sep the kernel may
        // refuse the earlier as-of date after the October posting; it must not post either way.)
        var context = Run.Plans.First(p => p.Actor == DemoActorRole.Agent && p.Stage != DemoStage.Setup).Context!;
        using var at = Run.Target.Clock.Set(Demo.Tallinn(Demo.Today, 18));
        foreach (var (asOf, month) in new[] { (new DateOnly(2026, 10, 31), October), (new DateOnly(2026, 9, 30), September) })
        {
            foreach (var project in time.Where(e => Demo.MonthStart(e.Date("date")) == month && e.Str("projectCode") != "INTERNAL").Select(e => e.Str("projectCode")).Distinct())
            {
                var simulated = await Run.Kernel.SimulateAsync(context, new PostProjectWip(Guid.NewGuid(), project, asOf), Demo.Ct);
                Assert.Empty(simulated.JournalEntries);
                if (month == October)
                {
                    Assert.True(simulated.Succeeded, Demo.Canonical(simulated.Errors));
                }
                else if (!simulated.Succeeded)
                {
                    Assert.All(simulated.Errors, e => Assert.Equal("wip-as-of-not-before-last", e.Rule));
                }
            }
        }
    }

    [Fact]
    public void DD38_V9_every_audit_record_has_its_actor_a_reason_and_a_demo_source()
    {
        Passed("V9");
        Assert.All(Run.Audit, a =>
        {
            Assert.False(string.IsNullOrWhiteSpace(a.Provenance.Reason), $"{a.CommandName} has no reason.");
            Assert.Single(a.Provenance.Sources, s => s.Kind == "demo");
        });
        Assert.All(Run.Kernel.Audit.Where(a => a.Company == Run.Report.Company), a => Assert.Contains(a.PlanId, Run.PlanIds));
    }

    [Fact]
    public void DD79_V10_ecb_rates_is_paused_in_the_setup_plan_with_the_packs_and_no_schedule_ran()
    {
        Passed("V10");
        var pausePlan = Assert.Single(Run.Plans, p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "schedule.pause"));
        Assert.Equal(DemoStage.Setup, pausePlan.Stage);
        var names = pausePlan.Plan.Commands.Select(Demo.ContractName).ToArray();
        Assert.Contains("countrypack.apply", names);
        Assert.Equal("ecb-rates", Demo.Json(pausePlan.Plan.Commands.Single(c => Demo.ContractName(c) == "schedule.pause")).Str("code"));
        Assert.DoesNotContain(Run.Kernel.Log, e => e.ContractName == "schedule.run-recorded");
        Assert.DoesNotContain(Run.Kernel.Audit, a => a.Actor.Kind == ActorKind.System && a.Company == Run.Report.Company);
    }

    [Fact]
    public void No_entry_posts_into_a_month_that_was_closed_when_it_committed()
    {
        // CLAUDE.md: no postings into closed periods; spec 2.4: nothing is back-dated into a closed month.
        var closedAt = new Dictionary<int, (bool Closed, DateOnly Month)>();
        var events = Run.Kernel.Log.Where(e => e.ContractName is "period.closed" or "period.reopened").ToArray();
        var order = Run.CommitOrder;
        var timeline = events.Select(e => (Index: order[e.CommandId], Closed: e.ContractName == "period.closed", Month: Demo.Json(e.Event).Date("start"))).OrderBy(e => e.Index).ToArray();
        foreach (var posted in Run.Kernel.Journal)
        {
            var index = order[posted.CommandId];
            var month = Demo.MonthStart(posted.Entry.PostingDate);
            var state = timeline.Where(t => t.Month == month && t.Index < index).Select(t => (bool?)t.Closed).LastOrDefault() ?? false;
            Assert.False(state, $"Entry {posted.Sequence} posts on {posted.Entry.PostingDate} into a month closed at the time.");
        }
    }

    [Fact]
    public void Numbers_are_gapless_and_unique_per_series()
    {
        // CLAUDE.md: invoice numbers are gapless and unique per series under concurrency (four lanes here).
        var drawn = Run.Kernel.Audit.Where(a => a.Company == Run.Report.Company).SelectMany(a => a.Numbers).ToArray();
        Assert.NotEmpty(drawn);
        foreach (var series in drawn.GroupBy(n => n.Series))
        {
            var sequences = series.Select(n => n.Sequence).Order().ToArray();
            Assert.Equal(sequences.Length, sequences.Distinct().Count());
            Assert.Equal(Enumerable.Range(0, sequences.Length).Select(i => sequences[0] + i), sequences);
            Assert.Equal(series.Count(), series.Select(n => n.Value).Distinct().Count());
        }
    }

    [Fact]
    public void Parallel_lanes_of_one_stage_never_share_a_stream_a_record_or_a_number_series()
    {
        // Spec 2.5, the lane rule, checked from the plans' results independently of the engine's own check.
        foreach (var stage in Run.Committed.Where(s => s.Plan.Stage is not (DemoStage.Setup or DemoStage.Close)).GroupBy(s => (s.Plan.BusinessDate, s.Plan.Stage)))
        {
            var owner = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var sent in stage)
            {
                var touched = sent.Result.Events.Select(e => "stream " + e.Stream)
                    .Concat(sent.Result.Records.Select(r => "record " + r.Record))
                    .Concat(sent.Result.Numbers.Select(n => "series " + n.Series))
                    .Distinct();
                foreach (var item in touched)
                {
                    if (owner.TryGetValue(item, out var lane))
                    {
                        Assert.True(lane == sent.Plan.Lane, $"{item} is written by lanes {lane} and {sent.Plan.Lane} on {stage.Key.BusinessDate} ({stage.Key.Stage}).");
                    }
                    else
                    {
                        owner[item] = sent.Plan.Lane;
                    }
                }
            }
        }
    }

    [Fact]
    public void Plans_hold_at_most_250_steps_and_every_id_is_a_version_5_demo_id()
    {
        // Spec 2.1 and 2.5: plan, command and record ids are DemoIds (version 5, never 8); one plan is at most 250 steps.
        // A command may still refer to a record the kernel created with a derived id (version 8, e.g. a bank entry of an
        // imported statement line, which the import command gives no id of its own) or to the dev seed's principals.
        var known = new HashSet<Guid> { DevTenant.TenantId, DevTenant.AdminPersonId, DevTenant.AccountantPersonId, DemoActors.AgentId };
        Assert.All(Run.Plans, p =>
        {
            Assert.InRange(p.Plan.Commands.Count, 1, CommandPlan.DefaultMaxSteps);
            Assert.True(IsVersion5(p.Plan.PlanId), $"Plan {p.Key} has id {p.Plan.PlanId}.");
        });
        foreach (var (plan, command, name, json) in Run.Commands)
        {
            Assert.True(IsVersion5(command.CommandId), $"{name} in {plan.Key} has command id {command.CommandId}.");
            foreach (var id in GuidsIn(json).Where(g => !known.Contains(g) && !DerivedIds.IsReserved(g)))
            {
                Assert.True(IsVersion5(id), $"{name} in {plan.Key} carries the id {id}, which is not a demo id.");
            }
        }
    }

    [Fact]
    public async Task Verify_does_not_pass_a_run_that_stopped_after_its_company_plan_or_has_a_record_without_a_demo_source()
    {
        // A verify that always passes is the plausible wrong implementation: here returns are missing (V4), the periods
        // are not those of 2.4 (V7), and one command came from outside the generator (V9).
        var target = new MemoryTarget();
        var partial = await Demo.RunAsync(Demo.SmallRun(), target, TodayTests.CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);
        Assert.NotEmpty(partial.Committed);
        var context = new CommandContext(target.Tenant, new CompanyId(DemoIds.Company(Demo.CompanyName)), DemoActors.Owner, Provenance: new Provenance("By hand"));
        using (target.Clock.Set(Demo.Tallinn(Demo.Today, 18)))
        {
            var byHand = await target.Kernel.ExecuteAsync(context, new NewDay.Modules.Finance.CreateDimension(Guid.NewGuid(), "HAND", "By hand"), Demo.Ct);
            Assert.True(byHand.Committed, Demo.Canonical(byHand.Errors));
        }

        var verify = await DemoGenerator.VerifyAsync(Demo.SmallRun(), target, new DemoRunSettings { SystemClock = Demo.SystemClock(Demo.SystemDate) }, Demo.Ct);

        Assert.False(verify.Passed);
        foreach (var id in new[] { "V4", "V7", "V9" })
        {
            var check = Assert.Single(verify.Checks, c => c.Id == id);
            Assert.False(check.Passed, $"{id} passed on an unfinished run.");
            Assert.NotEmpty(check.Findings);
        }

        Assert.True(Assert.Single(verify.Checks, c => c.Id == "V1").Passed);
    }

    private IEnumerable<System.Text.Json.JsonElement> LateInvoices()
    {
        // The purchase invoice posted while September was reopened, dated in September.
        var order = Run.CommitOrder;
        var reopen = Run.Kernel.Log.Single(e => e.ContractName == "period.reopened");
        var closedAgain = Run.Kernel.Log.Last(e => e.ContractName == "period.closed" && Demo.Json(e.Event).Date("start") == September);
        return Run.EventsWithLog("purchase.invoice-posted")
            .Where(e => order[e.Recorded.CommandId] > order[reopen.CommandId] && order[e.Recorded.CommandId] < order[closedAgain.CommandId])
            .Select(e => e.Json);
    }

    private static bool IsVersion5(Guid id)
    {
        var b = id.ToByteArray(bigEndian: true);
        return (b[6] >> 4) == 5 && (b[8] & 0xC0) == 0x80;
    }

    private static IEnumerable<Guid> GuidsIn(System.Text.Json.JsonElement e)
    {
        switch (e.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    foreach (var g in GuidsIn(p.Value))
                    {
                        yield return g;
                    }
                }

                break;
            case System.Text.Json.JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    foreach (var g in GuidsIn(item))
                    {
                        yield return g;
                    }
                }

                break;
            case System.Text.Json.JsonValueKind.String:
                if (Guid.TryParseExact(e.GetString(), "D", out var id))
                {
                    yield return id;
                }

                break;
            default:
                break;
        }
    }
}
