using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Contracts.Tests.ContractTestData;
using static NewDay.Modules.Contracts.Tests.RefusalData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Spec contracts §9.3, C50–C59 (#304): the scheduled input pre-checks every due contract of a run over all contracts by
/// simulation and fills <c>refused</c>; the run leaves those contracts out, records each with
/// <c>contract.billing-refused</c> and a warning, and bills the rest in one atomic plan. "Run d" is the occurrence of
/// the daily <c>contract-billing</c> schedule (arguments <c>{}</c>) on date d, with the input built with a kernel.
/// </summary>
public sealed class RefusedContractRunTests
{
    private static string[] StepNamesOf(IEnumerable<AuditRecord> audited) => [.. audited.Select(a => a.CommandName)];

    [Fact]
    public async Task C50_the_pre_check_lists_ct_8_and_the_occurrence_bills_ct_1_and_records_ct_8_as_refused()
    {
        // [SCENARIO] C50
        var kit = RefusalKit.Start(Ct1Contract(), Ct8Contract(), Block(CustomerE));

        var report = await kit.TickAsync(Nov(1));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Empty(report.Errors);

        // The input simulated the single-contract runs of CT-1 and CT-8 (1 Nov) as the schedule's principal, each with its
        // own kernel-derived id, and wrote nothing itself.
        var simulated = kit.Spy.SimulatedRuns();
        Assert.Equal([Ct1, Ct8], simulated.Select(s => s.Run.ContractCode).Order(StringComparer.Ordinal).ToArray());
        Assert.All(simulated, s =>
        {
            Assert.Equal(Nov(1), s.Run.BillingDate);
            Assert.Null(s.Run.Refused);
            Assert.True(DerivedIds.IsReserved(s.Run.CommandId), "The pre-check's command id is derived (spec §9 decision 1.3).");
            Assert.Equal((TestContexts.Default.Actor, Company), (s.Context.Actor, s.Context.Company));
        });
        Assert.Equal(2, simulated.Select(s => s.Run.CommandId).Distinct().Count());
        Assert.Equal(0, kit.Spy.Executed);

        // The committed command: {1 Nov, null, refused [CT-8: customer.blocked …]}.
        var run = kit.RunOf(Nov(1));
        Assert.Equal((Nov(1), (string?)null), (run.BillingDate, run.ContractCode));
        var listed = Assert.Single(run.Refused!);
        Assert.Equal(Ct8, listed.Code);
        AssertErrors([CustomerBlocked], listed.Errors);

        // Three audited steps, the billing ones as test-user.
        var audited = kit.Audited(Nov(1));
        Assert.Equal(["contract.run-billing", "sales.post-invoice", "schedule.record-run"], StepNamesOf(audited));
        Assert.All(audited.Where(a => a.CommandName != "schedule.record-run"), a => Assert.Equal(TestContexts.Default.Actor, a.Actor));

        // SI-1 for CT-1 exactly as C6.
        var invoice = Invoice(kit.Kernel, "SI-1");
        Assert.Equal(
            (CustomerC, Nov(1), Nov(1), 349.90m, 83.98m, 433.88m, "CT-1"),
            (invoice.CustomerId, invoice.PostingDate, invoice.VatDate, invoice.Net, invoice.Tax, invoice.Total, invoice.Reference));
        JsonEqual(new ContractBillingState(Ct1, [new ContractBilledPeriod(Nov(1), Nov(30), "SI-1", 349.90m)]), Billing(kit.Kernel, Ct1));
        AssertGapless(kit.Kernel, 1);

        // On CT-8's billing stream: exactly one contract.billing-refused {CT-8, 1 Nov, 30 Nov, 1 Nov, the same errors}.
        var refused = Assert.IsType<ContractBillingRefused>(Assert.Single(BillingStream(kit.Kernel, Ct8)));
        Assert.Equal((Ct8, Nov(1), Nov(30), Nov(1)), (refused.Code, refused.PeriodStart, refused.PeriodEnd, refused.BillingDate));
        AssertErrors([CustomerBlocked], refused.Errors);
        Assert.DoesNotContain(LoggedEvents<SalesInvoicePosted>(kit.Kernel), i => i.CustomerId == CustomerE);

        // The run step carries the warning contract.period-not-billed (contract CT-8, periodStart, error).
        var warning = Assert.Single(kit.RunAuditOf(Nov(1)).Warnings);
        Assert.Equal(ContractErrors.PeriodNotBilled, warning.Code);
        Assert.Equal(["contract=CT-8", "error=customer.blocked", "periodStart=2026-11-01"], ArgsOf(warning.Args));

        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 1, 0, 1), Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)));

        // The ledger holds the open refusal.
        var open = Billing(kit.Kernel, Ct8)!.Refusal;
        Assert.NotNull(open);
        Assert.Equal((Nov(1), Nov(30), Nov(1), Nov(1)), (open.PeriodStart, open.PeriodEnd, open.FirstBillingDate, open.LatestBillingDate));
        AssertErrors([CustomerBlocked], open.Errors);
        Assert.Empty(Billing(kit.Kernel, Ct8)!.Periods);
    }

    [Fact]
    public void C51_simulating_the_committed_command_gives_the_same_steps_events_warning_and_numbers_and_writes_nothing()
    {
        // [SCENARIO] C51: simulate equals commit for the plan as composed, with the same refused list, in process.
        var kernel = NewKernel(CustomerECommand(), Ct1Contract(), Ct8Contract(), Block(CustomerE));
        var command = SchedulerRun(Nov(1), [Refusal(Ct8, CustomerBlocked)]);
        var before = Snapshot(kernel);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));

        Assert.Equal(before, Snapshot(kernel));
        Assert.Null(Billing(kernel, Ct8));
        Assert.Null(Billing(kernel, Ct1));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.False(simulated.Committed);
        Assert.Equal(["SI-1"], simulated.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal(["contract.run-billing", "sales.post-invoice"], StepNames(simulated));
        var refused = Assert.Single(EventsOf<ContractBillingRefused>(simulated));
        Assert.Equal((Ct8, Nov(1), Nov(30), Nov(1)), (refused.Code, refused.PeriodStart, refused.PeriodEnd, refused.BillingDate));
        AssertErrors([CustomerBlocked], refused.Errors);
        Assert.Equal(Ct1, Assert.Single(EventsOf<ContractPeriodInvoiced>(simulated)).Code);
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 1, 0, 1), Assert.Single(EventsOf<ContractBillingRunCompleted>(simulated)));
        Assert.Equal([ContractErrors.PeriodNotBilled], simulated.Warnings.Select(w => w.Code).ToArray());

        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal(Describe(simulated), Describe(executed));
        Assert.Equal(Json(simulated.Warnings), Json(executed.Warnings));
        Assert.NotNull(Billing(kernel, Ct8)!.Refusal);
    }

    [Fact]
    public async Task C52_ct_8_refused_leaves_no_gap_and_is_billed_the_day_after_e_is_unblocked()
    {
        // [SCENARIO] C52: CT-1 (C), CT-8 (E blocked), CT-9 "Backup" for D 1 × 20.00. CT-8 sits between CT-1 and CT-9 in
        // code order; refusing it draws no number, so CT-9 gets SI-2.
        var ct9 = new CreateContract(Id(), "CT-9", CustomerD, "Backup", Nov(1), BillingInterval.Monthly, BillingTiming.InAdvance, [Line("Backup", 1m, 20.00m)]);
        var kit = RefusalKit.Start(Ct1Contract(), Ct8Contract(), ct9, Block(CustomerE));

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(1))).Outcome);

        Assert.Equal([(Ct1, Nov(1), "SI-1"), ("CT-9", Nov(1), "SI-2")], Invoiced(kit.Kernel));
        Assert.Equal(20.00m, Invoice(kit.Kernel, "SI-2").Net);
        AssertGapless(kit.Kernel, 2);
        Assert.Equal(Ct8, Assert.Single(Refusals(kit.Kernel)).Code);

        kit.Do(Unblock(CustomerE));
        kit.Spy.Clear();
        var second = await kit.TickAsync(Nov(2));

        Assert.Equal(ScheduleRunOutcome.Succeeded, second.Outcome);
        Assert.Equal([Ct8], kit.Spy.SimulatedCodes());
        Assert.Equal((Ct8, Nov(1), "SI-3"), Invoiced(kit.Kernel)[^1]);
        var invoice = Invoice(kit.Kernel, "SI-3");
        Assert.Equal((CustomerE, Nov(2), Nov(2), 100.00m), (invoice.CustomerId, invoice.PostingDate, invoice.VatDate, invoice.Net));
        Assert.Null(Assert.Single(kit.Audited(Nov(2)).Select(a => a.Command).OfType<PostSalesInvoice>()).SupplyDate);
        AssertGapless(kit.Kernel, 3);
        Assert.Null(Billing(kit.Kernel, Ct8)!.Refusal);
        Assert.Single(Refusals(kit.Kernel));
        Assert.Null(kit.RunOf(Nov(2)).Refused);
        JsonEqual(new ContractBillingRunCompleted(Nov(2), null, 1, 0), LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)[^1]);
    }

    [Fact]
    public async Task C53_a_refused_contract_with_a_backlog_is_left_out_whole_and_recorded_once_for_its_oldest_period()
    {
        // [SCENARIO] C53: CT-10 "Licences" for E (blocked), monthly in advance from 1 Sep, 10 × 1.11; CT-1.
        var kit = RefusalKit.Start(ContractFor("CT-10", CustomerE, Sep(1), 1.11m, 10m, "Licence"), Ct1Contract(), Block(CustomerE));

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(1))).Outcome);

        var refused = Assert.Single(Refusals(kit.Kernel));
        Assert.Equal(("CT-10", Sep(1), Sep(30), Nov(1)), (refused.Code, refused.PeriodStart, refused.PeriodEnd, refused.BillingDate));
        AssertErrors([CustomerBlocked], refused.Errors);
        Assert.Equal([(Ct1, Nov(1), "SI-1")], Invoiced(kit.Kernel));
        Assert.Empty(Billing(kit.Kernel, "CT-10")!.Periods);
        AssertGapless(kit.Kernel, 1);

        // remaining counts due periods of contracts not in refused only: CT-10's three periods are not "remaining".
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 1, 0, 1), Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)));
    }

    [Fact]
    public async Task C54_a_missing_exchange_rate_refuses_ct_5_until_the_rate_is_valid_and_then_bills_it_with_nobody_acting()
    {
        // [SCENARIO] C54: the USD rate 0.9 is valid only from 2 Nov.
        var ct5 = MonthlyContract("CT-5", Nov(1), Line("Hosting", 1m, 100.00m), currency: Usd);
        var kit = RefusalKit.Start(new CreateCurrency(Id(), Usd, "US dollar", 2), new SetExchangeRate(Id(), Usd, Nov(2), 0.9m), Ct1Contract(), ct5);
        var noRate = new BillingError(FinanceErrors.CurrencyNoRate, "currency", "rate-valid-on-date", new Dictionary<string, string> { ["currency"] = Usd, ["date"] = "2026-11-01" }, "currency.set-exchange-rate");

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(1))).Outcome);

        Assert.Equal([(Ct1, Nov(1), "SI-1")], Invoiced(kit.Kernel));
        var refused = Assert.Single(Refusals(kit.Kernel));
        Assert.Equal(("CT-5", Nov(1), Nov(30), Nov(1)), (refused.Code, refused.PeriodStart, refused.PeriodEnd, refused.BillingDate));
        AssertErrors([noRate], refused.Errors);

        // The record shows the billing problem with code, field, rule, args and next step.
        var record = await RecordAsync(kit.Kernel, "CT-5");
        var problem = record.BillingProblem;
        Assert.NotNull(problem);
        Assert.Equal((Nov(1), Nov(30), Nov(1), Nov(1)), (problem.PeriodStart, problem.PeriodEnd, problem.FirstBillingDate, problem.LatestBillingDate));
        var shown = Assert.Single(problem.Errors);
        AssertError(noRate, new BillingError(shown.Code, shown.Field, shown.Rule, shown.Args, shown.SuggestedCommand));

        var second = await kit.TickAsync(Nov(2));

        Assert.Equal(ScheduleRunOutcome.Succeeded, second.Outcome);
        Assert.Null(kit.RunOf(Nov(2)).Refused);
        Assert.Equal(("CT-5", Nov(1), "SI-2"), Invoiced(kit.Kernel)[^1]);
        var invoice = Invoice(kit.Kernel, "SI-2");
        Assert.Equal((Usd, 0.9m, Nov(2), 100.00m), (invoice.Currency, invoice.ExchangeRate, invoice.PostingDate, invoice.Net));
        Assert.Null(Billing(kit.Kernel, "CT-5")!.Refusal);
        Assert.Null((await RecordAsync(kit.Kernel, "CT-5")).BillingProblem);
        Assert.Single(Refusals(kit.Kernel));
    }

    /// <summary>The invoices of C55's first run, in number order: CT-B1…CT-B5 for January to September, CT-B1…CT-B4 for October, CT-1 for November.</summary>
    private static (string Code, DateOnly Start, string Invoice)[] C55FirstRun()
    {
        var expected = new List<(string, DateOnly, string)>();
        var no = 1;
        for (var month = 1; month <= 9; month++)
        {
            for (var b = 1; b <= 5; b++)
            {
                expected.Add(($"CT-B{b}", new DateOnly(2026, month, 1), FormattableString.Invariant($"SI-{no++}")));
            }
        }

        for (var b = 1; b <= 4; b++)
        {
            expected.Add(($"CT-B{b}", Oct(1), FormattableString.Invariant($"SI-{no++}")));
        }

        expected.Add((Ct1, Nov(1), "SI-50"));
        return [.. expected];
    }

    private static Command[] C55Contracts() =>
        [.. Enumerable.Range(1, 5).Select(b => (Command)ContractFor($"CT-B{b}", CustomerC, D(2026, 1, 1))), Ct1Contract()];

    [Fact]
    public async Task C55_the_50_periods_are_chosen_round_by_round_so_a_backlog_does_not_keep_a_current_contract_waiting()
    {
        // [SCENARIO] C55, §9 decision 5: 55 periods of CT-B1…CT-B5 due (January–November) and CT-1's November.
        var kit = RefusalKit.Start(C55Contracts());

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(1))).Outcome);

        Assert.Equal(["CT-1", "CT-B1", "CT-B2", "CT-B3", "CT-B4", "CT-B5"], kit.Spy.SimulatedCodes().Order(StringComparer.Ordinal).ToArray());
        Assert.Null(kit.RunOf(Nov(1)).Refused);
        Assert.Equal(C55FirstRun(), Invoiced(kit.Kernel));
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 50, 6), Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)));
        Assert.Equal(52, kit.Audited(Nov(1)).Length);

        var second = await kit.TickAsync(Nov(2));

        Assert.Equal(ScheduleRunOutcome.Succeeded, second.Outcome);
        Assert.Equal(
            [("CT-B5", Oct(1), "SI-51"), ("CT-B1", Nov(1), "SI-52"), ("CT-B2", Nov(1), "SI-53"), ("CT-B3", Nov(1), "SI-54"), ("CT-B4", Nov(1), "SI-55"), ("CT-B5", Nov(1), "SI-56")],
            Invoiced(kit.Kernel)[50..]);
        JsonEqual(new ContractBillingRunCompleted(Nov(2), null, 6, 0), LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)[^1]);
        AssertGapless(kit.Kernel, 56);
    }

    [Fact]
    public void C55_a_run_a_person_submits_takes_the_same_rounds()
    {
        // §9 decision 5 is the run's rule, not the input's: the same 50 for a client run over all contracts.
        var kernel = NewKernel([.. C55Contracts()]);

        var result = Try(kernel, Run(Nov(1)));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(C55FirstRun(), Invoiced(kernel));
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 50, 6), Assert.Single(EventsOf<ContractBillingRunCompleted>(result)));
    }

    [Fact]
    public async Task C56_a_refused_contract_takes_no_slot_and_the_walk_stops_after_50_passed()
    {
        // [SCENARIO] C56: CT-00 for E (blocked) and CT-01…CT-51 for C, all from 1 Nov.
        Command[] contracts = [ContractFor("CT-00", CustomerE, Nov(1)), .. Enumerable.Range(1, 51).Select(n => (Command)ContractFor(Code2("CT-", n), CustomerC, Nov(1)))];
        var kit = RefusalKit.Start([.. contracts, Block(CustomerE)]);

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(1))).Outcome);

        // The walk: CT-00 (refused), CT-01…CT-50 (passed), then it stops; CT-51 is never simulated.
        Assert.Equal(["CT-00", .. Enumerable.Range(1, 50).Select(n => Code2("CT-", n))], kit.Spy.SimulatedCodes().Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("CT-51", kit.Spy.SimulatedCodes());
        Assert.Equal("CT-00", Assert.Single(kit.RunOf(Nov(1)).Refused!).Code);
        Assert.Equal(Enumerable.Range(1, 50).Select(n => (Code2("CT-", n), Nov(1), FormattableString.Invariant($"SI-{n}"))).ToArray(), Invoiced(kit.Kernel));
        Assert.Equal("CT-00", Assert.Single(Refusals(kit.Kernel)).Code);
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 50, 1, 1), Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)));
        Assert.Equal(52, kit.Audited(Nov(1)).Length);

        kit.Spy.Clear();
        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(2))).Outcome);

        Assert.Equal(["CT-00", "CT-51"], kit.Spy.SimulatedCodes().Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(("CT-51", Nov(1), "SI-51"), Invoiced(kit.Kernel)[^1]);
        Assert.Equal(Nov(2), Invoice(kit.Kernel, "SI-51").PostingDate);
        Assert.Equal([Nov(1), Nov(2)], Refusals(kit.Kernel).Select(r => r.BillingDate).ToArray());
        Assert.All(Refusals(kit.Kernel), r => Assert.Equal(("CT-00", Nov(1)), (r.Code, r.PeriodStart)));
        JsonEqual(new ContractBillingRunCompleted(Nov(2), null, 1, 0, 1), LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)[^1]);
        AssertGapless(kit.Kernel, 51);
    }

    [Fact]
    public async Task C57_the_walk_stops_after_50_refused_and_the_run_bills_only_contracts_before_the_last_listed()
    {
        // [SCENARIO] C57: CT-1 and CT-E01…CT-E52 for E (blocked), all from 1 Nov. "CT-1" sorts before "CT-E01".
        Command[] contracts = [Ct1Contract(), .. Enumerable.Range(1, 52).Select(n => (Command)ContractFor(Code2("CT-E", n), CustomerE, Nov(1)))];
        var kit = RefusalKit.Start([.. contracts, Block(CustomerE)]);

        var report = await kit.TickAsync(Nov(1));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Empty(report.Errors);
        var walked = Enumerable.Range(1, 50).Select(n => Code2("CT-E", n)).ToArray();
        Assert.Equal([Ct1, .. walked], kit.Spy.SimulatedCodes().Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(walked, kit.RunOf(Nov(1)).Refused!.Select(r => r.Code).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal([(Ct1, Nov(1), "SI-1")], Invoiced(kit.Kernel));
        Assert.Equal(walked, Refusals(kit.Kernel).Select(r => r.Code).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(50, kit.RunAuditOf(Nov(1)).Warnings.Count(w => w.Code == ContractErrors.PeriodNotBilled));
        Assert.Null(Billing(kit.Kernel, "CT-E51"));
        Assert.Null(Billing(kit.Kernel, "CT-E52"));
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 1, 2, 50), Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)));
    }

    [Fact]
    public void C57_with_50_listed_the_run_bills_no_contract_after_the_last_listed_one_in_the_walk_order()
    {
        // §9 decision 2, "when the walk stopped early": with 50 entries the run cannot know what lies after the last one,
        // so CT-Z (after CT-E50 in code order, not blocked) waits and counts in remaining.
        var listed = Enumerable.Range(1, 50).Select(n => Refusal(Code2("CT-E", n), CustomerBlocked)).ToArray();
        Command[] contracts = [Ct1Contract(), ContractFor("CT-Z", CustomerC, Nov(1)), .. Enumerable.Range(1, 50).Select(n => (Command)ContractFor(Code2("CT-E", n), CustomerE, Nov(1)))];
        var kernel = NewKernel([CustomerECommand(), .. contracts, Block(CustomerE)]);

        var result = Try(kernel, SchedulerRun(Nov(1), listed));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal([Ct1], EventsOf<ContractPeriodInvoiced>(result).Select(e => e.Code).ToArray());
        Assert.Null(Billing(kernel, "CT-Z"));
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 1, 1, 50), Assert.Single(EventsOf<ContractBillingRunCompleted>(result)));
    }

    [Fact]
    public async Task C58_twelve_contracts_all_refused_alike_refuse_the_occurrence_with_that_error()
    {
        // [SCENARIO] C58: every checked contract (12, at least 10) refused with customer.blocked: systemic.
        var kit = RefusalKit.Start([.. Enumerable.Range(1, 12).Select(n => (Command)ContractFor(Code2("CT-E", n), CustomerE, Nov(1))), Block(CustomerE)]);
        var log = kit.Kernel.Log.Count;

        var report = await kit.TickAsync(Nov(1));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        var error = Assert.Single(report.Errors);
        Assert.Equal((SalesErrors.CustomerBlocked, "steps[0].arguments", "customer-not-blocked"), (error.Code, error.Field, error.Rule));
        Assert.Equal(["contracts=12"], ArgsOf(error.Args));
        Assert.Equal(12, kit.Spy.SimulatedCodes().Length);

        // No step ran: nothing billed, no refusal recorded.
        Assert.DoesNotContain(kit.Kernel.Audit, a => a.CommandName == "contract.run-billing");
        Assert.Empty(Refusals(kit.Kernel));
        Assert.Empty(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel));
        AssertGapless(kit.Kernel, 0);
        Assert.All(kit.Kernel.Log.Skip(log), e => Assert.StartsWith("schedule", e.Stream.Category, StringComparison.Ordinal));
    }

    [Fact]
    public async Task C58_the_input_returns_the_systemic_error_on_its_step_with_how_many_contracts_were_checked()
    {
        var kit = RefusalKit.StartWith(null, [.. Enumerable.Range(1, 12).Select(n => (Command)ContractFor(Code2("CT-E", n), CustomerE, Nov(1))), Block(CustomerE)]);

        var result = await kit.PrepareAsync(Nov(1), index: 2);

        Assert.Null(result.Command);
        var error = Assert.Single(result.Errors);
        Assert.Equal((SalesErrors.CustomerBlocked, "steps[2].arguments", "customer-not-blocked"), (error.Code, error.Field, error.Rule));
        Assert.Equal(["contracts=12"], ArgsOf(error.Args));
    }

    [Fact]
    public async Task C58_nine_contracts_all_refused_are_not_systemic_and_the_occurrence_records_nine_refusals()
    {
        var kit = RefusalKit.Start([.. Enumerable.Range(1, 9).Select(n => (Command)ContractFor(Code2("CT-E", n), CustomerE, Nov(1))), Block(CustomerE)]);

        var report = await kit.TickAsync(Nov(1));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal(9, kit.RunOf(Nov(1)).Refused!.Count);
        Assert.Equal(Enumerable.Range(1, 9).Select(n => Code2("CT-E", n)).ToArray(), Refusals(kit.Kernel).Select(r => r.Code).Order(StringComparer.Ordinal).ToArray());
        Assert.All(Enumerable.Range(1, 9), n => Assert.NotNull(Billing(kit.Kernel, Code2("CT-E", n))!.Refusal));
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 0, 0, 9), Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)));
        AssertGapless(kit.Kernel, 0);
    }

    [Fact]
    public async Task C58_ten_refused_with_different_first_codes_are_not_systemic()
    {
        // Decision 1.6 needs the same first error code everywhere: five blocked, five without a rate.
        Command[] givens =
        [
            new CreateCurrency(Id(), Usd, "US dollar", 2),
            .. Enumerable.Range(1, 5).Select(n => (Command)ContractFor(Code2("CT-E", n), CustomerE, Nov(1))),
            .. Enumerable.Range(1, 5).Select(n => (Command)ContractFor(Code2("CT-U", n), CustomerC, Nov(1), currency: Usd)),
            Block(CustomerE),
        ];
        var kit = RefusalKit.Start(givens);

        var report = await kit.TickAsync(Nov(1));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal(10, Refusals(kit.Kernel).Length);
        Assert.Equal(5, Refusals(kit.Kernel).Count(r => r.Errors[0].Code == FinanceErrors.CurrencyNoRate));
    }

    [Fact]
    public async Task C59_an_input_built_without_a_kernel_never_pre_checks_and_the_run_is_atomic_as_today()
    {
        // [SCENARIO] C59
        var kit = RefusalKit.Start(Ct1Contract(), Ct8Contract(), Block(CustomerE));

        var report = await kit.TickAsync(Nov(1), new ContractBillingInput());

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == SalesErrors.CustomerBlocked && e.Field == "customerId");
        AssertGapless(kit.Kernel, 0);
        Assert.Null(Billing(kit.Kernel, Ct1));
        Assert.Empty(Refusals(kit.Kernel));
        Assert.Empty(kit.Spy.Simulated);
    }

    [Fact]
    public async Task C59_a_request_without_state_is_not_pre_checked()
    {
        var kit = RefusalKit.StartWith(null, Ct1Contract(), Ct8Contract(), Block(CustomerE));
        var step = new RunContractBilling(DerivedId(), new DateOnly(2020, 1, 1));

        var result = await kit.PrepareAsync(Nov(1), step, withState: false);

        Assert.Empty(result.Errors);
        var command = Assert.IsType<RunContractBilling>(result.Command);
        Assert.Equal((step.CommandId, Nov(1), (string?)null), (command.CommandId, command.BillingDate, command.ContractCode));
        Assert.Null(command.Refused);
        Assert.Empty(kit.Spy.Simulated);

        // Submitted as it is, the run is atomic: CT-8's invoice step refuses it whole.
        var run = kit.Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Refused(run, SalesErrors.CustomerBlocked, "customerId");
        Assert.Null(Billing(kit.Kernel, Ct1));
        Assert.Empty(Refusals(kit.Kernel));
    }

    [Fact]
    public void The_kernel_factory_is_not_called_before_the_first_pre_check()
    {
        // §9.2: the input can be registered before the kernel exists.
        var calls = 0;

        _ = new ContractBillingInput(() =>
        {
            calls++;
            throw new InvalidOperationException("No kernel yet.");
        });

        Assert.Equal(0, calls);
    }
}
